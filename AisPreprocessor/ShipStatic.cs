using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AisPreprocessor;

public sealed class ShipStatic : IDisposable
{
    private readonly string _mmsi;
    private readonly string _folder;
    private readonly bool _dryRun;
    private readonly string _pathFinal;
    private readonly string _pathTmp;
    private ShipStaticModel? _model;
    private bool _dirty;
    private readonly object _sync = new();
    private readonly bool _silenceConflicts;

    public ShipStatic(string mmsi, string folder, bool dryRun, bool silenceConflicts = false)
    {
        _mmsi = mmsi ?? throw new ArgumentNullException(nameof(mmsi));
        _folder = folder ?? throw new ArgumentNullException(nameof(folder));
        _dryRun = dryRun;
        _silenceConflicts = silenceConflicts;
        _pathFinal = Path.Combine(_folder, $"{_mmsi}.json");
        _pathTmp = Path.Combine(_folder, $"{_mmsi}.json.tmp");

        LoadIfExists();
    }

    public string Mmsi => _mmsi;

    private void LoadIfExists()
    {
        if (!File.Exists(_pathFinal))
        {
            _model = new ShipStaticModel { Mmsi = _mmsi };
            _dirty = false;
            return;
        }

        var json = File.ReadAllText(_pathFinal);
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        try
        {
            _model = JsonSerializer.Deserialize<ShipStaticModel>(json, opts) ?? new ShipStaticModel { Mmsi = _mmsi };
            _dirty = false;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: failed to deserialize ship static for {_mmsi}: {ex.Message}");
            _model = new ShipStaticModel { Mmsi = _mmsi };
            _dirty = false;
        }
    }

    public ShipStaticModel Snapshot() => _model ?? new ShipStaticModel { Mmsi = _mmsi };

    // Merge non-null fields from incoming ShipData into the static model.
    // If a contradiction is detected (existing non-null value != incoming non-null different value), throw.
    public void UpdateFromShipData(ShipData d)
    {
        if (d is null) throw new ArgumentNullException(nameof(d));
        lock (_sync)
        {
            if (_model is null) _model = new ShipStaticModel { Mmsi = _mmsi };

        static string? Normalize(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var trimmed = s.Trim();
            // Treat these literals as missing
            if (trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Undefined", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Undefinite", StringComparison.OrdinalIgnoreCase))
                return null;
            return trimmed;
        }

            void MergeField(Func<string?> getter, Action<string?> setter, string? incoming, string fieldName)
            {
                incoming = Normalize(incoming);
                if (incoming is null) return; // treat Unknown/empty as missing
                var current = Normalize(getter());
                if (current is null)
                {
                    setter(incoming);
                    _dirty = true;
                }
                else if (!string.Equals(current, incoming, StringComparison.Ordinal))
                {
                    if (_silenceConflicts)
                    {
                        // ignore incoming value silently
                        return;
                    }
                    throw new InvalidOperationException($"Contradiction for {_mmsi} field {fieldName}: existing='{current}' incoming='{incoming}'");
                }
            }

            MergeField(() => _model.Name, v => _model.Name = v, d.Name, nameof(ShipStaticModel.Name));
            MergeField(() => _model.CallSign, v => _model.CallSign = v, d.Callsign, nameof(ShipStaticModel.CallSign));
            MergeField(() => _model.VesselType, v => _model.VesselType = v, d.ShipType, nameof(ShipStaticModel.VesselType));
            MergeField(() => _model.Imo, v => _model.Imo = v, d.IMO, nameof(ShipStaticModel.Imo));
            // Destination dynamic; no static merge
        }
    }

    public void SaveIfDirty()
    {
        lock (_sync)
        {
            if (!_dirty) return;
            if (_dryRun)
            {
                Console.WriteLine($"[dry-run] would save ship static: {_pathFinal}");
                _dirty = false;
                return;
            }

            var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            };
            var json = JsonSerializer.Serialize(_model, opts);

            Directory.CreateDirectory(_folder);
            // Create/overwrite tmp with exclusive access, then durable flush
            using (var fs = new FileStream(_pathTmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var sw = new StreamWriter(fs))
            {
                sw.Write(json);
                sw.Flush();
                fs.Flush(true);
            }
            if (File.Exists(_pathFinal))
                File.Delete(_pathFinal);
            File.Move(_pathTmp, _pathFinal);
            _dirty = false;
        }
    }

    public void Dispose()
    {
        try
        {
            SaveIfDirty();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error saving ship static for {_mmsi}: {ex.Message}");
        }
    }

}

public class ShipStaticModel
{
    public string Mmsi { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? CallSign { get; set; }
    public string? VesselType { get; set; }
    public string? Imo { get; set; }
}
