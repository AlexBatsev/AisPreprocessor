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

            // Numeric static fields: Width and Length
            void MergeNumeric(Func<double?> getter, Action<double?> setter, double? incoming, string fieldName)
            {
                if (!incoming.HasValue) return;
                var current = getter();
                if (!current.HasValue)
                {
                    setter(incoming);
                    _dirty = true;
                }
                else if (Math.Abs(current.Value - incoming.Value) > 1e-6)
                {
                    if (_silenceConflicts)
                        return;
                    throw new InvalidOperationException($"Contradiction for {_mmsi} field {fieldName}: existing='{current}' incoming='{incoming}'");
                }
            }

            MergeNumeric(() => _model.Width, v => _model.Width = v, d.Width, nameof(ShipStaticModel.Width));
            MergeNumeric(() => _model.Length, v => _model.Length = v, d.Length, nameof(ShipStaticModel.Length));
            MergeNumeric(() => _model.Draught, v => _model.Draught = v, d.Draught, nameof(ShipStaticModel.Draught));

            // Additional string static fields
            MergeField(() => _model.TypeOfMobile, v => _model.TypeOfMobile = v, d.TypeOfMobile, nameof(ShipStaticModel.TypeOfMobile));
            MergeField(() => _model.CargoType, v => _model.CargoType = v, d.CargoType, nameof(ShipStaticModel.CargoType));
            MergeField(() => _model.PositionFixingDevice, v => _model.PositionFixingDevice = v, d.PositionFixingDevice, nameof(ShipStaticModel.PositionFixingDevice));
            MergeField(() => _model.DataSourceType, v => _model.DataSourceType = v, d.DataSourceType, nameof(ShipStaticModel.DataSourceType));
            MergeField(() => _model.A, v => _model.A = v, d.A, nameof(ShipStaticModel.A));
            MergeField(() => _model.B, v => _model.B = v, d.B, nameof(ShipStaticModel.B));
            MergeField(() => _model.C, v => _model.C = v, d.C, nameof(ShipStaticModel.C));
            MergeField(() => _model.D, v => _model.D = v, d.D, nameof(ShipStaticModel.D));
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
                WriteIndented = true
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
    public double? Width { get; set; }
    public double? Length { get; set; }
    public double? Draught { get; set; }
    public string? TypeOfMobile { get; set; }
    public string? CargoType { get; set; }
    public string? PositionFixingDevice { get; set; }
    public string? DataSourceType { get; set; }
    public string? A { get; set; }
    public string? B { get; set; }
    public string? C { get; set; }
    public string? D { get; set; }
}
