**Technical Design — AIS CSV Preprocessor**

Purpose
- Capture the implementation-level design for converting large AIS CSV inputs into compact, per-ship time-series CSVs and supporting metadata.

Operational Simplicity
- **Code simplicity is a key invariant.** If any final outputs exist for an input's date, the input is refused and not processed. No partial processing per-input is allowed: outputs are produced only by this app, and inputs are either processed entirely or skipped.

Input
- Input folder contains `.zip` files; each `.zip` contains exactly one `.csv` with AIS records.
- Typical input size: 0.5 – 20 GB per file.
- Input files are left unchanged after processing.
- Input zip naming convention expected: `aisdk-YYYY-MM-DD.zip` (date portion used for T0 selection if config.json absent).

High-level Architecture
- Console app (net9.0) using CsvHelper for streaming parse.
- Main components:
  - CLI / Runner: enumerates input files, schedules per-file worker tasks.
  - Worker (per input file): parses CSV, applies mapping, encodes fields, emits per-ship temporary files, and produces final outputs on success.
  - Dictionary Manager (global): maintains dynamic string→index dictionaries persisted in `config.json`.
  - Output Writer: handles per-ship CSVs and per-ship static JSON writes (uses `.csv.tmp` intermediate files during processing).
  - Conflict Logger: writes per-ship conflict CSVs (primary) and optional JSONL index to `outputFolder/conflicts/`.
  - Shutdown/Runner: the `Runner` handles Ctrl+C, cancellation, and finalization semantics.

Data Formats
- `outputFolder/config.json` (global state)
  - Contains: `dynamicDictionaries` (object — maps field name to array of string values), `t0` (string, required — date-only `YYYY-MM-DD`, interpreted as `00:00:00` UTC), `lastUpdated` (ISO timestamp UTC), `version` (int), `software` (object). Small and written on shutdown (atomic tmp -> rename).
  - T0 selection rule: if `config.json` does not exist on first run, pick `t0` from input filenames by choosing the file with the youngest timestamp in its name (example: `aisdk-2025-03-16.zip` → `t0 = "2025-03-16"`) and use that date as `t0`.
  - Processed-file detection: decide which input files need processing by checking which per-ship-per-day output files would be produced and whether they exist (see Input → Output mapping below). No separate manifest is required; detection is by output presence.
  - Atomic write: write to `config.json.tmp` then rename to `config.json` to ensure either old or new file is present after write. Persistence is performed on shutdown by the `Config` singleton that holds T0 and dynamic dictionaries in-memory; workers mutate the in-memory structures while running and the process writes `config.json` on normal completion or in the Ctrl+C handler.

- Per-ship static JSON: `outputFolder/<MMSI>/<MMSI>.json` (written when worker completes file or updates static fields).

-- Per-ship-per-day numeric CSVs:
  - Naming: `outputFolder/<MMSI>/<yyyy-MM-dd>.csv` (final file; no sequence suffix in this design).
  - Intermediate when processing: `<yyyy-MM-dd>.csv.tmp` (file lives inside the ship's `<MMSI>/` folder) then atomically rename to final name when complete.
  - Encoding: UTF-8, comma-separated, CRLF line endings (Windows), invariant decimal point (`.`), headerless.
  - Missing values: empty cell (i.e., ,, between commas).
  - Column order (11 columns total):
    1. `Time` (long?) — signed 64-bit seconds from T0; empty cell for null
    2. `Latitude` (double?) — decimal or empty
    3. `Longitude` (double?) — decimal or empty
    4. `NavigationalStatusIndex` (int?) — dictionary index or empty
    5. `ROT` (double?) — decimal or empty
    6. `SOG` (double?) — decimal or empty
    7. `COG` (double?) — decimal or empty
    8. `Heading` (int?) — integer or empty
    9. `Draught` (double?) — decimal or empty
   10. `DestinationIndex` (int?) — dictionary index or empty
   11. `EtaSecondsUntil` (long?) — signed 64-bit seconds until ETA relative to the record Time; integer or empty

Static vs Dynamic Fields
- Static fields (stored once per MMSI in `<MMSI>.json`): TypeOfMobile, MMSI, IMO, Callsign, Name, ShipType, CargoType, Width, Length, Draught, PositionFixingDevice, DataSourceType, A, B, C, D.
  - All static fields are serialized explicitly into `<MMSI>.json`; null values are written as JSON `null`.
  - Literal `Unknown`, `Undefined`, or `Undefinite` (any casing) are treated as missing (null) and ignored so later real values do not count as contradictions.
- Dynamic fields (time-series in per-day CSVs; strings are dictionary-indexed): Timestamp (→ Time), Latitude, Longitude, NavigationalStatus, ROT, SOG, COG, Heading, Destination, ETA (→ EtaSecondsUntil). Dynamic string values equal to `Unknown`, `Undefined`, or `Undefinite` are normalized to null (no dictionary entry; empty CSV cell).

CSV parsing examples & rules

**Complete end-to-end example: from input CSV line to final output**

1. **Input CSV line** (from `test-data/aisdk-2025-03-16.csv`):
   ```
   16/03/2025 00:00:00,AtoN,992651010,55.884242,12.759092,Unknown value,,,,,Unknown,Unknown,STAFFANSBANK EAST,Undefined,,,,Undefined,,Unknown,,AIS,,,,
   ```

2. **Parsing with CsvHelper + ShipDataMap**:
   - CsvHelper reads the CSV line and uses `ShipDataMap` (a custom `ClassMap<ShipData>`) to map columns to `ShipData` properties.
   - `ShipDataMap` defines column index → property mappings and type conversions (e.g., DateTime parsing, nullable numerics).
   - Result: a populated `ShipData` object.

3. **ShipData object content** (after parsing):
   ```csharp
   new ShipData
   {
       Timestamp = new DateTime(2025, 3, 16, 0, 0, 0, DateTimeKind.Utc),
       TypeOfMobile = "AtoN",
       MMSI = 992651010,
       Latitude = 55.884242,
       Longitude = 12.759092,
       NavigationalStatus = "Unknown value",
       ROT = null,              // empty cell
       SOG = null,              // empty cell
       COG = null,              // empty cell
       Heading = null,          // empty cell
      IMO = null,              // "Unknown" → parse fails for int? → null
      Callsign = "Unknown",  // non-empty string value preserved for string static fields
       Name = "STAFFANSBANK EAST",
       ShipType = null,         // "Undefined" → null
       CargoType = null,        // empty cell
       Width = null,            // empty cell
       Length = null,           // empty cell
       PositionFixingDevice = null,  // empty cell
       Draught = null,          // "Undefined" → parse fails for double? → null
       Destination = null,      // empty cell
      ETA = null,              // "Unknown" → parse fails for DateTime? → null
       DataSourceType = null,   // empty cell
       A = null, B = null, C = null, D = null  // "AIS" and empties → nulls for int? fields
   }
   ```

4. **Transformation to ShipDataOut**:
   - Worker applies transformation logic to create `ShipDataOut` object:
     - **Static fields** (TypeOfMobile, MMSI, IMO, Callsign, Name, ShipType, CargoType, Width, Length, PositionFixingDevice, DataSourceType, A, B, C, D) → extracted and written to `<MMSI>.json` (not in CSV).
     - **Dynamic fields** (Timestamp, Latitude, Longitude, NavigationalStatus, ROT, SOG, COG, Heading, Draught, Destination, ETA) → transformed to output columns.
     - **String → dictionary index**: for non-empty NavigationalStatus and Destination, worker requests index from DictionaryManager:
      - NavigationalStatus = "Unknown value" → `Config` assigns index 0 (first entry in `navigationalStatus` array).
       - Destination = null (empty) → remains null (empty cell in output).
   - **Time calculation**: `(Timestamp - t0).TotalSeconds` = `(2025-03-16 00:00:00 - 2025-03-16 00:00:00)` = 0 seconds.
   - **ETA transformation**: ETA is null → `EtaSecondsUntil` = null (empty cell).

5. **ShipDataOut object content**:
   ```csharp
   new ShipDataOut
   {
       Time = 0L,                        // 0 seconds from t0
       Latitude = 55.884242,
       Longitude = 12.759092,
       NavigationalStatusIndex = 0,     // "Unknown value" → dictionary index 0
       ROT = null,
       SOG = null,
       COG = null,
       Heading = null,
       Draught = null,
       DestinationIndex = null,         // Destination was null/empty → no index
       EtaSecondsUntil = null
   }
   ```

6. **Final output CSV line** (written to `outputFolder/992651010/992651010-2025-03-16.csv`):
   ```
   0,55.884242,12.759092,0,,,,,,,
   ```
   - Column breakdown:
     1. `Time` = `0`
     2. `Latitude` = `55.884242`
     3. `Longitude` = `12.759092`
     4. `NavigationalStatusIndex` = `0`
     5. `ROT` = `` (empty)
     6. `SOG` = `` (empty)
     7. `COG` = `` (empty)
     8. `Heading` = `` (empty)
     9. `Draught` = `` (empty)
     10. `DestinationIndex` = `` (empty)
     11. `EtaSecondsUntil` = `` (empty)

7. **Side effects**:
   - **Static JSON** (`outputFolder/992651010/992651010.json`) is created/updated with:
     ```json
     {
       "mmsi": 992651010,
       "typeOfMobile": "AtoN",
       "imo": null,
       "callsign": null,
       "name": "STAFFANSBANK EAST",
       "shipType": null,
       "cargoType": null,
       "width": null,
       "length": null,
       "positionFixingDevice": null,
       "dataSourceType": null,
       "a": null,
       "b": null,
       "c": null,
       "d": null
     }
     ```
  - **config.json** is persisted on shutdown by the `Config` singleton; during the run workers only mutate `Config` in-memory:
     ```json
     {
       "version": 1,
       "t0": "2025-03-16",
       "lastUpdated": "2025-11-17T12:34:56Z",
       "dynamicDictionaries": {
         "navigationalStatus": ["Unknown value"],
         "destination": []
       },
       "software": { "name": "ais-preprocessor", "version": "0.1.0" }
     }
     ```

**General parsing rules**:
- **Empty cell / whitespace / literal `Unknown`/`Undefined`/`Undefinite`** → normalized to `null` for all string fields → empty cell in output CSV.
- **Non-empty string fields (NavigationalStatus, Destination)**: all non-empty strings except exact literals `Unknown`, `Undefined`, or `Undefinite` are added to `dynamicDictionaries`. Phrases like `Unknown value` are indexed normally.
- **Empty string / ignored literals** (NavigationalStatus, Destination): no dictionary entry (null → empty cell).
- **Non-numeric tokens in numeric columns** (e.g., any of these literals in numeric fields): parse fails → map to `null` → empty cell + Warning.
- **Time calculation**: `Time = (long)(Timestamp - t0).TotalSeconds` (negative allowed).
- **ETA transformation**: valid ETA → `(ETA - Timestamp).TotalSeconds`; invalid/ignored literal → null.

Dry-run sampling (quick mode)
- `--dry-run=quick` sampling policy: sample up to `min(1000, max(100, floor(0.0001 * rows)))` rows per input file, stratified by selecting evenly across the file (approximate equal offsets). `--dry-run=full` processes all rows.

Startup validation and orphan `.csv.tmp` handling
- On startup the Runner MUST scan the output folder for any existing `*.csv.tmp` files. If any are found, the Runner MUST throw an exception and abort (fail-fast) so the operator can inspect leftovers and decide recovery. The app intentionally fails rather than attempting automatic recovery.

Input → Output mapping (deciding targets)
- Deterministic rule to compute which per-ship-per-day CSVs an input file would produce:
  1. Stream the input CSV rows once; for each parsed row map `MMSI` and the row-time → UTC date (from `t0` + Time seconds).
  2. For each unique `(MMSI, yyyy-mm-dd)` observed, that pair defines a target output file `<yyyy-mm-dd>.csv` inside that ship's folder.
  3. The Runner should compute this set by fast single-pass sampling or full scan depending on mode; use full scan for real runs, sampling allowed for quick dry-run.


Conflicts: the project uses a simple same-Time deduplication rule.
- If multiple rows share the same `Time` for the same `(MMSI, date)`, keep the first row observed and skip all subsequent rows with that exact `Time`.
- Writers should track the set of `Time` values already written for their `(MMSI, date)` and silently skip duplicates.
- No conflict CSVs or JSONL aggregates are produced for intra-run same-Time duplicates under this rule.
- Existing-file behavior remains unchanged: if a final per-ship-per-day CSV already exists from a prior run, the worker MUST abort processing that input and require operator intervention (do not attempt to merge or overwrite existing final files).

Worker Behavior
- One worker per input file. Worker responsibilities:
  - Stream-parse the CSV using `CsvHelper` and `ShipDataMap` (a custom CsvHelper ClassMap that maps CSV columns to `ShipData` C# class properties).
  - Maintain in-memory per-ship buffers and write intermediate per-ship `.csv.tmp` CSVs as it progresses.
  - On successful completion of the input file:
    - Finalize any `.csv.tmp` files by renaming to final CSV filenames.
    - Write per-ship static JSON files (do not attempt to auto-merge static contradictions; treat as error unless in non-strict dry-run mode).
    - Static-contradiction error handling (strict mode): on detection of conflicting non-null static values for a ship (e.g., different IMO for same MMSI), the worker MUST:
      - Log an error at `Error` severity including input filename, MMSI, field name, existing value, and new value.
      - Mark the input file as failed for that worker (worker stops processing further rows in that input), and write an explanatory conflict CSV under `outputFolder/<MMSI>/<MMSI>-static-contradiction.csv`.
      - Return control to the Runner; the Runner continues processing other inputs.
    - In non-strict (`--dry-run=non-strict`) mode: log at `Warning` severity, skip updating the static value, and continue processing.
    - Workers update the in-memory `Config` singleton; `config.json` is persisted on shutdown (normal completion) or in the Ctrl+C handler.
  - If the worker detects merge conflicts (see thresholds below), do not merge. Instead, write an explanatory per-ship conflict CSV named `outputFolder/<MMSI>/<MMSI>-yyyy-mm-dd.conflict.N.csv` (N increments) as the primary artifact, and optionally append a compact JSONL index line to `outputFolder/conflicts/<timestamp>-conflicts.jsonl` for search/analytics. In either case, skip writing/overwriting the target per-ship-per-day final CSV for that input.

`config.json` Structure and Semantics
- Small, authoritative file written atomically (tmp -> rename) by the process on shutdown using the `Config` singleton.
- Contains persistent dictionaries required for stable indexing across runs. `t0` is required and authoritative in this file.
- Example (canonical minimal snapshot):
```json
{
  "version": 1,
  "t0": "2025-03-16",
  "lastUpdated": "2025-11-17T12:00:00Z",
  "dynamicDictionaries": {
    "navigationalStatus": ["Under way using engine","At anchor","Moored"],
    "destination": ["ROTTERDAM","AMSTERDAM"]
  },
  "software": { "name": "ais-preprocessor", "version": "0.1.0" }
}
```

 Dictionary Persistence Policy
 - In-progress per-ship CSVs use the `.csv.tmp` suffix: `<yyyy-MM-dd>.csv.tmp` inside the ship folder.
 - If the process is terminated (Ctrl+C):
  - Immediate-abort behavior: the runtime cancels workers and does not attempt cleanup.
  - Partial `.tmp` files remain in the output; users can inspect and remove them manually.
  - `config.json` is written on shutdown (normal completion) or in the Ctrl+C handler; while running, workers only mutate the in-memory `Config` singleton.

Durability and Atomicity
- Use atomic writes for `config.json` and for final rename of `.csv.tmp` → final CSV.
- `config.json` writes are performed by the process on shutdown via the `Config` singleton; workers must not directly write `config.json` to disk.

Shutdown and Cancellation
- The app registers a console cancel handler that signals cancellation tokens to workers.
- Chosen behavior: immediate abort. On Ctrl+C, cancel workers; no extra cleanup performed by the app.

Parallelism
- Default: `max(1, floor(LogicalProcessors / 2))` worker threads, configurable via `--parallelism`.

CLI (complete surface)
- `--input-folder <path>` (required) — folder containing input `.zip` files
- `--output-folder <path>` (required) — folder for output CSVs, JSONs, and `config.json`
- `--parallelism <N>` (optional) — default: `floor(LogicalProcessors / 2)`, min 1
- `--dry-run[=quick|full]` (optional) — quick (default) samples rows; full processes all rows without writing final outputs
- `--verbosity <info|debug|warning|error>` (optional) — default: `info`
- `--config-file <path>` (optional) — default: `${outputFolder}/config.json`
- `--precheck` (optional) — run dry-run validation before normal run
- `--no-merge` (optional) — skip merging; write new temp files instead (debugging)
- `--help` / `-h` — show help
 - `--silence-conflicts` (optional) — ignore static-field contradictions silently. When enabled, `ShipStatic.UpdateFromShipData` will skip updates where the incoming value differs from the stored value instead of throwing; no error or warning is emitted.

Logging
- Console + rotating log files written to `outputFolder/logs/` with configurable verbosity.
- Ensure logs indicate when files completed and when conflicts emitted.

Testing Strategy (NUnit)
- Unit tests:
  - `ShipData` → `ShipDataOut` mapping tests (edge cases, date parsing, missing values).
  - Conflict detection unit tests with crafted records to trigger thresholds.
- Integration tests:
  - End-to-end dry-run processing of `test-data/aisdk-2025-03-16.zip` asserting expected per-ship outputs (counts, dictionary sizes).
  - Re-runnability test: run twice — second run should skip already-processed files by checking the per-ship-per-day outputs that would be produced; if a new input file appears, only it is processed.

 Dictionary Persistence Policy
 - Append-only in-memory during runs: workers encountering a new string value add it to the `Config` singleton in-memory dictionaries via `GetOrAddIndex`. Indices are stable for the run. `config.json` is persisted on shutdown.
 - Reuse existing indices: lookups always use exact-string equality. No fuzzy matching.
 - Compaction: disabled by default to keep indices stable. If compaction is desired, it must be an explicit offline operation that rewrites CSVs or provides a mapping table and a migration tool; do not perform automatic compaction at runtime.

 Implementation Notes
 - Create `IOutputWriter` abstraction and `NullOutputWriter` for dry-run (see CLI and Dry-run sections above).
 - Use the `Config` singleton (instead of a Coordinator + DictionaryManager) to hold `T0` and dynamic dictionaries in-memory; workers call `Config.GetOrAddIndex` while processing.
 - Implement worker lifecycle: parsing → buffer → flush `.csv.tmp` → final rename. `config.json` persistence happens on shutdown by serializing `Config` to disk atomically.
 - Add NUnit test project and scaffold tests (see Testing Strategy above).

Document History
- Created: 2025-11-14
- Author: design session (interactive)
