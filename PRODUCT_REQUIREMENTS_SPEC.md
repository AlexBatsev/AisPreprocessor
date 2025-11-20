# AIS Preprocessor — Product Requirements Specification

Short summary
- Purpose: convert bulky AIS CSV input (zipped CSV files) into compact, per-ship, per-day numeric CSVs and ship-level JSON, with reusable dynamic-value dictionaries and safe re-runs.

Operational Simplicity
- **Code simplicity is a key invariant.** If any final outputs exist for an input's date, the input is refused and not processed. No partial processing per-input is allowed: outputs are produced only by this app, and inputs are either processed entirely or skipped.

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
 - `outputFolder/<MMSI>/<yyyy-mm-dd>.csv` — headerless numeric CSV with daily time-series records for the ship (no compression). While processing, writers MUST use a temporary filename `<yyyy-mm-dd>.csv.tmp` inside the ship folder and atomically rename to the final filename on successful completion. On startup the Runner MUST fail-fast if any `*.csv.tmp` files are present so the operator can inspect and recover.

`config.json` (minimal schema)
- `version` (int)
- `t0` (string) — date only `YYYY-MM-DD` (T0 at 00:00:00)
- `lastUpdated` (string ISO timestamp UTC)
- `dynamicDictionaries` (object) — maps dynamic field names to arrays of values (index -> string) for fields like `navigationalStatus`, `destination`, etc.
- `software` (object): `{ name, version }`

Static vs dynamic fields
- Static (stored in `<MMSI>.json`): TypeOfMobile, MMSI, IMO, Callsign, Name, ShipType, CargoType, Width, Length, Draught, PositionFixingDevice, DataSourceType, A, B, C, D.
  - All static properties are serialized into `<MMSI>.json` explicitly; null values are written as JSON `null`.
  - Any string value equal to `Unknown`, `Undefined`, or `Undefinite` (case-insensitive) is treated as missing (null) and does not trigger contradiction when replaced by a real value later.
- Dynamic (time-series, dictionary-indexed where string): Timestamp (-> Time), Latitude, Longitude, NavigationalStatus, ROT, SOG, COG, Heading, Destination, ETA. String values equal to `Unknown`, `Undefined`, or `Undefinite` (case-insensitive) are treated as null (no dictionary entry).

-Per-ship per-day CSV format
- File: `outputFolder/<MMSI>/<yyyy-mm-dd>.csv`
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
- Literal `Unknown`, `Undefined`, or `Undefinite` (any casing) are normalized to missing (null) for both static and dynamic string fields and are never stored nor indexed.
- No numeric sentinels like `-1` or `Int64.MinValue` are used in CSV; instead empties map to nullable types in C#.

Merge, deduplication & conflicts
- Simple same-Time rule: if multiple rows share the same `Time` for the same `(MMSI, date)`, keep the first row observed and skip all subsequent rows with that exact `Time`. No additional numeric or spatial threshold checks are performed.
- Writers should track the set of `Time` values already written for their `(MMSI, date)` and silently skip duplicates.
- No conflict CSVs or JSONL aggregates are produced for intra-run same-Time duplicates under this rule.
- Existing-file behavior remains unchanged: if a final per-ship-per-day CSV already exists from a prior run, the worker MUST abort processing that input and require operator intervention (do not attempt to merge or overwrite existing final files).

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
 - `--silence-conflicts` (optional) — when present, static-field contradictions are ignored silently (no error, no log); use with care. This is intended for noisy inputs where static fields like `Name` or `HomePort` change frequently and should not fail processing.

Logging
- Console + rotating log files written to `outputFolder/logs/` with configurable verbosity.

Concurrency and re-runnability
- By default, process multiple ZIP files in parallel (per-file threads) while streaming CSV rows.
- The app is safe to re-run. Processed-status is determined by checking output artifacts (per-ship-per-day files) — if the per-ship per-day files already exist and contain the same records, the file will be skipped or merged depending on flags.

Processed detection
- The app decides which input files need processing by deterministically computing the set of per-ship-per-day output files an input would produce (see TDD Input→Output mapping). If all target outputs already exist and contain no changes, the input may be skipped. This deterministic mapping allows safe re-runs without a separate manifest.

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
