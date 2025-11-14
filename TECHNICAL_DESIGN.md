**Technical Design — AIS CSV Preprocessor**

Purpose
- Capture the implementation-level design for converting large AIS CSV inputs into compact, per-ship time-series CSVs and supporting metadata.

High-level Architecture
- Console app (net9.0) using CsvHelper for streaming parse.
- Main components:
  - CLI / Runner: enumerates input files, schedules per-file worker tasks.
  - Worker (per input file): parses CSV, applies mapping, encodes fields, emits per-ship temporary files, and produces final outputs on success.
  - Dictionary Manager (global): maintains dynamic string→index dictionaries persisted in `config.json`.
  - Output Writer: handles per-ship CSVs and per-ship static JSON writes (uses `.tmp` intermediate files during processing).
  - Conflict Logger: writes compact JSON line diffs to `outputFolder/conflicts/` as `*.jsonl`.
  - Shutdown/Coordinator: handles Ctrl+C, cancellation, and finalization semantics.

Data Formats
- `outputFolder/config.json` (global state)
  - Contains: `dictionaries` (map name→array), `T0` (if used), `processedFiles` manifest (filenames → metadata). Small and written on each change.
  - Atomic write: write to `config.json.tmp` then rename to `config.json`.

- Per-ship static JSON: `outputFolder/<MMSI>/<MMSI>.json` (written when worker completes file or updates static fields).

- Per-ship-per-day numeric CSVs:
  - Naming: `outputFolder/<MMSI>/<MMSI>-yyyy-mm-dd.csv`
  - Intermediate when processing: `...-yyyy-mm-dd.tmp.csv`
  - Headerless numeric CSV rows: compressed numeric columns and nullable index columns represented as empty cells.
  - Missing values: empty cell (i.e., ,, between commas).

- Conflicts: central JSONL files in `outputFolder/conflicts/<timestamp>-conflicts.jsonl`.
  - Per-line minimal JSON format: `{ "inputFile": "...", "mmsi": 123456789, "timestamp": "2025-03-16T00:00:00Z", "diff": { "lat": [old,new], "lon": [old,new] } }`

Worker Behavior
- One worker per input file. Worker responsibilities:
  - Stream-parse the CSV using `CsvHelper` and `ShipDataMap`.
  - Maintain in-memory per-ship buffers and write intermediate per-ship `.tmp` CSVs as it progresses.
  - On successful completion of the input file:
    - Finalize any `.tmp` files by renaming to final CSV filenames.
    - Write/merge per-ship static JSON files.
    - Notify the Coordinator/Main to update `config.json.processedFiles` and other dictionaries.
  - If the worker detects merge conflicts per PRS thresholds, emit a JSONL line to the central conflicts folder.

`config.json` Semantics
- Small and authoritative. Written after each update (worker completion or dictionary change) using atomic replace.
- Contains persistent dictionaries required for stable indexing across runs.

Temporary Files and Ctrl+C Behavior
- In-progress per-ship CSVs use the `".tmp"` suffix: `<MMSI>-yyyy-mm-dd.tmp.csv`.
- If the process is terminated (Ctrl+C):
  - Immediate-abort behavior: the runtime cancels workers and does not attempt cleanup.
  - Partial `.tmp` files remain in the output; users can inspect and remove them manually.
  - `config.json` is written on each change; files completed before the signal will have already updated the manifest.

Conflict Handling
- Centralized conflicts location: `outputFolder/conflicts/`.
- Minimal per-line JSON diffs (compact) to ease indexing and reduce size.

Durability and Atomicity
- Use atomic writes for `config.json` and for final rename of `.tmp` → final CSV.
- Keep `config.json` writes low-latency: worker signals main or writes directly (implementation may have worker write atomically to `config.json.tmp` then rename) — current preference: worker performs the atomic write when its file completes.

Shutdown and Cancellation
- The app registers a console cancel handler that signals cancellation tokens to workers.
- Chosen behavior: immediate abort. On Ctrl+C, cancel workers; no extra cleanup performed by the app.

Parallelism
- Default: `max(1, floor(LogicalProcessors / 2))` worker threads, configurable via `--parallelism`.

CLI (suggested)
- `ais-preprocessor --input inputFolder --output outputFolder --parallelism 4 --dry-run`
  - `--dry-run` uses a NullWriter variant which performs parsing and validation without writing final outputs (still produces `.tmp` if you choose to simulate them).

Logging
- Console + file logging with rolling files recommended. Ensure logs indicate when files completed and when conflicts emitted.

Testing Strategy (NUnit)
- Unit tests:
  - `ShipData` → `ShipDataOut` mapping tests (edge cases, date parsing, missing values).
  - Conflict detection unit tests with crafted records to trigger thresholds.
- Integration tests:
  - End-to-end dry-run processing of `test-data/sample.csv` asserting expected per-ship outputs (counts, dictionary sizes).
  - Re-runnability test: run twice — second run should skip already-processed files from `processedFiles` manifest; if a new input file appears, only it is processed.

Implementation Notes / Next Steps
- Create `IOutputWriter` abstraction and `NullOutputWriter` for dry-run.
- Implement `DictionaryManager` with thread-safe maps and atomic snapshots to `config.json`.
- Implement worker lifecycle: parsing → buffer → flush `.tmp` → final rename → atomic `config.json` update.
- Add NUnit test project and scaffold chosen tests.

Appendix: Config Keys (recommended)
- `dictionaries`: object of named arrays
- `processedFiles`: object keyed by filename with { status: "done", completedAt: "...", sha256?: "..." }
- `T0`: optional timebase used for time delta encoding

Document History
- Created: 2025-11-14
- Author: design session (interactive)
