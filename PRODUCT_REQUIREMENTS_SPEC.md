# AIS Preprocessor — Product Requirements Specification

Short summary
- Purpose: convert bulky AIS CSV input (zipped CSV files) into compact, per-ship, per-day numeric CSVs and ship-level JSON, with reusable dynamic-value dictionaries and safe re-runs.

Input
- Folder of `.zip` files; each `.zip` contains exactly one `.csv` with AIS records.
- Typical input file size: 0.5 — 20 GB.

High-level behavior
- Console app run on demand.
- Parallel processing: multiple `.zip` files processed in parallel (default parallelism = floor(logical processors / 2), min 1). Each CSV is streamed in its own thread.
- Input `.zip` files are left unchanged after processing.

T0 rules
- `T0` is stored in `config.json` in the output folder as a date-only string `YYYY-MM-DD` (interpreted as `00:00:00` UTC).
- If no `config.json` exists, `T0` is selected from input filenames — choose the file with the youngest timestamp in its name (example: `aisdk-2025-03-16.zip`), and use that date.

Output layout
- `outputFolder/config.json` — stores `T0`, `lastUpdated`, `version`, `dynamicDictionaries`, and `software` metadata (JSON keys use camelCase).
- `outputFolder/<MMSI>/<MMSI>.json` — static ship data (one file per unique MMSI). Static fields are written once; if a static field later differs between records, the app throws an explanatory exception (static-contradiction is fatal unless in dry-run non-strict mode).
- `outputFolder/<MMSI>/<MMSI>-yyyy-mm-dd.0.csv` — headerless numeric CSV with daily time-series records for the ship (no compression).

`config.json` (minimal schema)
- `version` (int)
- `t0` (string) — date only `YYYY-MM-DD` (T0 at 00:00:00)
- `lastUpdated` (string ISO timestamp UTC)
- `dynamicDictionaries` (object) — maps dynamic field names to arrays of values (index -> string) for fields like `navigationalStatus`, `destination`, etc.
- `software` (object): `{ name, version }`

Static vs dynamic fields
- Static (stored in `<MMSI>.json`): TypeOfMobile, MMSI, IMO, Callsign, Name, ShipType, CargoType, Width, Length, PositionFixingDevice, DataSourceType, A, B, C, D
- Dynamic (time-series, dictionary-indexed where string): Timestamp (-> Time), Latitude, Longitude, NavigationalStatus, ROT, SOG, COG, Heading, Draught, Destination, ETA

Per-ship per-day CSV format
- File: `outputFolder/<MMSI>/<MMSI>-yyyy-mm-dd.0.csv`
- Encoding: UTF-8, comma separated, CRLF line endings on Windows, invariant decimal point (`.`), headerless.
- Column order (position → C# property name & type):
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

- CSV empty cells map to nullable C# properties (e.g., `double?`, `int?`, `long?`).

Dictionaries and indexing
- Only dynamic string fields are dictionary-encoded and persisted in `config.json` under `dynamicDictionaries`.
- Dictionary values are arrays; indices are zero-based and written as integers in CSV when present, otherwise the column is empty.

Missing values and representation
- Empty CSV cells represent missing values for all column types.
- No numeric sentinels like `-1` or `Int64.MinValue` are used in CSV; instead empties map to nullable types in C#.

Merge, deduplication & conflicts
- When processing a ZIP that produces per-ship-per-day files, if an existing file for the same ship/day exists, the app will load it read-write, merge the new data keeping strict time-increasing order and deduplicate.
- Deduplication strategy: smart per-record merge — prefer non-null fields from the new record to overwrite nulls in existing record.
- If both existing and new records have different non-null numeric/string values for the same `Time`, conflict detection rules apply. If a conflict is detected, conflicting lines are written to `outputFolder/<MMSI>/<MMSI>-yyyy-mm-dd.conflict.N.csv` (N increments) and the original merge is not silently overwritten.

Conflict detection thresholds (strict)
- Position: haversine distance > 5 meters → conflict
- SOG (speed): abs diff > 0.1 knots → conflict
- COG (course): circular diff > 1 degree → conflict
- Heading: abs diff > 2 degrees → conflict
- ROT: abs diff > 0.1 (deg/s) → conflict
- EtaSecondsUntil: abs diff > 30 seconds → conflict

Dry-run behavior
- `--dry-run` is supported and by default runs in `quick` mode (sample-based). It simulates the full pipeline without writing production outputs.
- `--dry-run=quick` (default) samples rows from each CSV to validate parsing, headers, dictionary growth, and partitioning. `--dry-run=full` performs the expensive full simulation (read all rows, simulate merges and conflict checks).
- Dry-run uses an in-memory writer (`NullWriter`) so no files are written.

CLI surface (accepted)
- `--input-folder <path>` (required)
- `--output-folder <path>` (required)
- `--parallelism <N>` default = floor(logical processors/2), min 1
- `--verbosity <info|debug|warning|error>` default `info`
- `--config-file <path>` (optional) — default `${outputFolder}/config.json`
- `--dry-run[=quick|full]` (optional) — `quick` default
- `--precheck` (optional) — run dry-run precheck before normal run
- `--no-merge` (optional) — skip merging, write new temp files instead (debugging)
- `--help` / `-h`

Logging
- Console + rotating log files written to `outputFolder/logs/` with configurable verbosity.

Concurrency and re-runnability
- By default, process multiple ZIP files in parallel (per-file threads) while streaming CSV rows.
- The app is safe to re-run. Processed-status is determined by checking output artifacts (per-ship-per-day files) — if the per-ship per-day files already exist and contain the same records, the file will be skipped or merged depending on flags.

Processed detection
- The app decides which input files need processing by checking which per-ship-per-day output files would be produced and whether they exist. Files that would produce new/updated output are candidates for processing.

Retention
- Keep processed outputs forever (no automatic deletion or archival by the tool).

Security & privacy
- No special handling (no redaction/encryption) — this is a developer helper tool.

Notes for implementers
- Use PascalCase C# properties mapped to camelCase JSON keys via `System.Text.Json` naming policy.
- Implement an `IOutputWriter` interface and provide `FileWriter` and `NullWriter` to support dry-run.
- Read CSVs with streaming (`CsvHelper`) and register `ShipDataMap` for header mapping.

Change log
- PRS captures decisions agreed interactively: numeric CSV layout, empty-cell nulls, dictionaries for dynamic fields only, strict conflict thresholds, parallel per-file processing, quick dry-run default, logs to rotating files.
