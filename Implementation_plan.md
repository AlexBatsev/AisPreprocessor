Implementation Plan — AIS CSV Preprocessor

Purpose
- Concrete, actionable implementation steps derived from PRODUCT_REQUIREMENTS_SPEC.md and TECHNICAL_DESIGN.md.
- This plan is focused on delivering a working, tested, maintainable .NET 9 console tool that implements the TDD rules and the PRS requirements.

Operational Simplicity
- **Code simplicity is a key invariant.** If any final outputs exist for an input's date, the input is refused and not processed. No partial processing per-input is allowed: outputs are produced only by this app, and inputs are either processed entirely or skipped.

- Scope and priorities
- Phase 1 (MVP): parsing, `Config` singleton (in-memory) for dictionaries and T0, per-ship CSV writing (.csv.tmp -> rename), config.json load/save on startup/shutdown, `NullOutputWriter` for dry-run, and unit tests for parsing and config behavior.
- Phase 2: conflict detection and conflict CSVs, static JSON writes and static-contradiction handling, logging and rotating logs, parallel worker scheduling, startup validation for orphan .csv.tmp files.
- Phase 3: integration tests, performance tuning, optional features (JSONL conflict index, compaction tooling, offline merge tool).

Repository layout (suggested additions)
 - Solution layout:
   - `AisPreprocessor/` (existing project)
   - `AisPreprocessor.Tests/` (new NUnit test project, sibling project in the solution, file `AisPreprocessor.Tests.csproj`)
 - `AisPreprocessor/` (existing)
  - `Program.cs` (CLI + Runner)
    - CLI flags include `--silence-conflicts` to suppress static-field contradiction errors and logging.
  - `Worker.cs` (per-input worker implementation)
  - `Config.cs` (singleton: T0 + dynamic dictionaries)
  - `OutputManager.cs` (singleton: writer registry, finalize coordination, static-data cache)
  - `IShipDayWriter.cs` / `FileShipDayWriter.cs` / `NullShipDayWriter.cs` (per-ship-per-day writers)
  - `ShipStatic.cs` (per-MMSI static data; IDisposable; owns `<MMSI>.json` persistence)
  - `ShipData.cs` (existing input model)
  - `ShipDataMap.cs` (existing CsvHelper ClassMap)
  - `ShipDataOut.cs` (11-column output model)
  - `CsvHelpers.cs` (common CsvHelper configuration and converters)
  

Interfaces and key types (detailed)

OutputManager (singleton — no interface)
- Responsibilities:
  - Factory: `GetOrCreateWriter(mmsi, date, dryRun)` returns canonical `IShipDayWriter` per `(mmsi,date)` key.
  - Static data factory: `GetOrCreateStatic(mmsi, dryRun)` returns canonical `ShipStatic` instance per MMSI (caches living instances).
  - Lifecycle: `FinalizeAllAsync()` finalizes all open writers on shutdown/Ctrl+C; prevents double-finalize.
  - Startup validation: `CheckForOrphanTmpFiles(outputRoot)` aborts if `*.csv.tmp` or `*.json.tmp` found.
  - Folder management: `EnsureFolder(mmsi)` creates `outputRoot/<MMSI>/`.
- Access: `OutputManager.Instance` (Lazy<T> singleton).
- Constructor is private; all methods are thread-safe.

IShipDayWriter (interface for per-ship-per-day writers)
- Methods:
  - `Task WriteRowAsync(ShipDataOut row)` — serialize and buffer one row.
  - `Task FinalizeAsync()` — flush, durable sync (`FileStream.Flush(true)`), rename tmp→final, notify `OutputManager` to remove from registry.
  - `void Dispose()` — cleanup streams.

Implementations:
- `FileShipDayWriter` — writes to `<yyyy-MM-dd>.csv.tmp` inside `output/<MMSI>/`, renames to `<yyyy-MM-dd>.csv` on finalize.
- `NullShipDayWriter` — no-op for dry-run; tracks row count for reporting.

- ShipStatic (per-MMSI static data holder, implements IDisposable)
- Properties: MMSI, ShipName, CallSign, IMO, ShipType, Cargo, Width, Length, Draught, PositionFixingDevice, DataSourceType, A, B, C, D (nullable strings/numbers).
  - All static properties are serialized explicitly into `<MMSI>.json` and nulls are written as JSON `null`.
  - Destination is intentionally removed from static data (now purely dynamic and indexed) to avoid contradictions when it changes frequently.
- Responsibilities:
  - Loads existing `<MMSI>.json` on construction (or creates empty if missing).
  - Tracks dirty flag when fields change.
  - On `Dispose()`: if dirty, writes `<MMSI>.json.tmp` atomically → rename to `<MMSI>.json`.
  - Owns a per-instance lock (internal `object _lock`) for thread-safe field updates.
 - Construction and lifetime: `OutputManager.GetOrCreateStatic(mmsi, dryRun)` creates or returns a `ShipStatic` instance that is owned by the calling worker. Workers must keep `ShipStatic` instances for the lifetime of the worker (per-input-file) and dispose them when the worker finishes processing that input.
- Strict contradiction handling: when updating a non-null field with a different non-null value, `ShipStatic` throws `StaticContradictionException` (default) or logs warning (non-strict mode).

Config singleton (simple alternative to Coordinator + DictionaryManager)
 - Rationale: replace the more complex `Coordinator` + `DictionaryManager` components with a single in-memory `Config` singleton that holds `T0` and the nested concurrent dictionaries. This reduces moving parts and keeps persistent state in one place.
 - Structure:
   - `public sealed class Config` (singleton)
     - Properties:
       - `DateOnly T0 { get; set; }`
       - `ConcurrentDictionary<string, ConcurrentDictionary<string,int>> DynamicDictionaries` — maps field name → (value → index)
       - `ConcurrentDictionary<string,int> NextIndex` — optional per-field counters for assigning new indices atomically
     - Methods:
       - `int GetOrAddIndex(string fieldName, string value)` — thread-safe; uses `NextIndex` + `TryAdd` pattern to assign a monotonic integer index for new values.
       - `bool TryGetIndex(string fieldName, string value, out int index)`
      - `object BuildSerializableModel()` / `string ToJson()` — build a consistent serializable model containing `T0` and the dynamic dictionaries represented as index→value arrays. The method should atomically snapshot in-memory state (or copy under a brief lock) and return a POCO or JSON string ready for `SaveAsync` to write. Example output shape:
        ```json
        {
          "T0": "2025-03-16",
          "dynamicDictionaries": {
            "Cargo": ["", "CRUDE OIL", "CONTAINERS", "LNG"],
            "Destination": ["", "SINGAPORE", "ROTTERDAM"]
          }
        }
        ```
        Serializing arrays (index→value) preserves explicit numeric indices and makes loading deterministic for consumers.
       - `Task LoadAsync(string path)` / `Task SaveAsync(string path)` — load config.json into the singleton and write it back atomically when called.
 - Persistence policy (as you requested):
   - Load `config.json` into `Config` on startup.
   - Workers mutate `Config.DynamicDictionaries` concurrently while processing (via `GetOrAddIndex`).
  - On normal completion, and in the Ctrl+C handler, call `Config.SaveAsync(configPath)` to write `config.json` atomically (`config.json.tmp` -> `config.json`).
  - `config.json` schema (exact):
    - `version` (int)
    - `t0` (string, `YYYY-MM-DD`)
    - `lastUpdated` (string, ISO-8601 UTC timestamp)
    - `dynamicDictionaries` (object): maps field name (camelCase) → array of strings where array index == dictionary index
    - `software` (object): `{ "name": string, "version": string }`
    - All top-level keys use camelCase. Bump `version` when making incompatible schema changes.
 - Concurrency and index stability notes:
   - To ensure stable, zero-based indices for serialization, `GetOrAddIndex` must assign indices atomically. Use `Interlocked.Increment(ref counter)` per-field (store counters in `NextIndex`) to get monotonic increasing integers; store value→index in the inner `ConcurrentDictionary`.
   - When serializing, build the ordered value arrays by allocating an array sized to `maxIndex+1` and placing each value at its assigned index. This preserves index-to-value mapping across runs.
 - Crash / durability trade-offs:
  - The implementation persists `config.json` only on normal shutdown or in the Ctrl+C handler. Dictionary growth is kept in-memory during the run; abrupt process termination (e.g., SIGKILL / Task Manager) may lose in-run dictionary additions.

Worker lifecycle (per input zip)
- Start worker; open ZIP and stream CSV via `CsvHelper` with `ShipDataMap`.
- For each row:
  - Parse to `ShipData`.
  - Map to `ShipDataOut`:
    - Compute `Time` from `t0`.
    - For string dynamic fields: if non-empty and not equal to `Unknown`, `Undefined`, or `Undefinite` (case-insensitive), call `Config.Instance.GetOrAddIndex(field, value)` to obtain index; else leave `null`.
    - For numeric fields: parse with culture-invariant converters; non-numeric tokens mark `null` and log Warning.
    - Compute `EtaSecondsUntil` if ETA present.
  - Call `IShipDayWriter.WriteRowAsync(row)` and let the per-file writer buffer and flush when needed (based on rows, bytes, or time thresholds).
  - For static fields: acquire (or create) a `ShipStatic` instance on first encounter for the MMSI and cache it in the worker's per-MMSI map. Dispose all cached `ShipStatic` instances when the worker completes processing the input file. Example intent (not `using` per-row):
    ```csharp
    // Pseudocode in worker initialization
    var staticCache = new Dictionary<long, ShipStatic>();

    // On first row for mmsi:
    if (!staticCache.TryGetValue(mmsi, out var staticData))
        staticCache[mmsi] = staticData = OutputManager.Instance.GetOrCreateStatic(mmsi, dryRun);

    // Update fields via staticData; ShipStatic validates null→non-null vs contradictions.

    // On worker completion:
    foreach (var s in staticCache.Values) s.Dispose();
    ```
    - **Static-contradiction handling (inside `ShipStatic`):**
      - null→non-null: allowed; mark dirty.
      - non-null→different non-null:
        - **Strict (default):** throw `StaticContradictionException` → worker catches, logs Error, writes `<MMSI>-static-contradiction.csv`, aborts.
        - **Non-strict (`--dry-run=non-strict`):** log Warning, skip update, continue.
    - No manual write or locking needed; `Dispose()` handles persistence.
  - For existing per-ship-per-day files: **abort the worker and log an error**. Do not attempt to merge or write conflict CSVs for row-level discrepancies when a target per-ship-per-day file already exists from a prior run; require operator intervention.
- On successful completion:
  - Finalize and atomically rename `.csv.tmp` files to final names (via `IShipDayWriter.FinalizeAsync()`).
  - `ShipStatic.Dispose()` writes `<MMSI>.json` automatically if dirty.
  - Worker updates `Config` singleton in-memory; `Program` shutdown calls `Config.SaveAsync(configPath)` on exit/Ctrl+C.

Conflict detection implementation
- Simple same-Time rule: if multiple rows share the same `Time` for the same `(MMSI, date)`, keep the first row observed and skip all subsequent rows with that exact `Time`. No additional numeric or spatial threshold checks are performed.
- Implementation notes:
  - Writers should track the set of `Time` values already written for their `(MMSI, date)` and silently skip duplicates.
  - No conflict CSVs or JSONL aggregates are produced for intra-run same-Time duplicates under this rule.
  - Existing-file behavior remains unchanged: if a final per-ship-per-day CSV already exists from a prior run, abort the worker and require operator intervention (do not attempt to merge).

Re-run / Idempotency
- Quick heuristic: Runner extracts the input date from the input filename (expected `aisdk-YYYY-MM-DD.zip`). If final per-ship-per-day CSV files for that date already exist in the output tree, the Runner treats the input as already processed and skips it. For full correctness the Runner may still compute the exact set of per-ship-per-day targets by scanning the input; the filename-date heuristic is used as a fast pre-check.

Atomic file handling
 - Write temporary files with `.csv.tmp` suffix in the target directory.
 - Use `FileStream` + durable flush where possible before rename.
 - On rename failure, leave tmp file; operator must inspect.
 - On startup, Runner scans for `*.csv.tmp`; if found, abort and notify operator.

Logging and diagnostics
 - Use `Microsoft.Extensions.Logging` (console) and Serilog for file logging. Suggested minimal setup: `Serilog.Extensions.Logging` + `Serilog.Sinks.File` with `rollingInterval: RollingInterval.Day` and `retainedFileCountLimit = 14` (keeps two weeks).
 - Log levels controlled by `--verbosity` flag.
 - Log important events: input started/completed, per-ship file created, dictionary growth, conflicts emitted, static contradictions, config saves.

Testing plan
 - Unit tests (NUnit) in sibling project `AisPreprocessor.Tests`:
   - CSV parse edge cases with `ShipDataMap`.
   - `Config` concurrency tests (multiple threads adding indices deterministically).
   - `ShipData`→`ShipDataOut` mapping tests including Time/ETA calculations and non-numeric tokens mapping to `null`.
  - Conflict detection unit tests replaced with same-Time dedupe tests (ensure first-observed row kept, duplicates skipped).
 - Integration tests:
  - Dry-run quick on `test-data/aisdk-2025-03-16.zip` asserting dictionary sizes and per-ship counts.
  - Full dry-run that simulates static contradictions.

Acceptance criteria (simple):
- Unit tests: all unit tests pass locally (`dotnet test`).
- Integration dry-run: running `--dry-run=quick` on `test-data/aisdk-2025-03-16.zip` produces at least one per-ship-per-day output in simulated outputs and increases at least one dynamic dictionary array (size > 0).
- End-to-end run: running a real input produces final `.csv` files (no `.tmp` left) and `config.json` is written on shutdown.
- Static JSON creation: for ships present in input, `<MMSI>.json` files exist after a real run (unless dry-run), and contradictions are logged as errors.

Milestones and timeline (suggested)
 - Week 1: Phase 1 core plumbing — CLI, `ShipDataMap`, basic parsing, `Config` singleton, `OutputManager` singleton, `NullShipDayWriter`; load `config.json` on startup and save on shutdown.
 - Week 2: Implement `FileShipDayWriter`, per-ship `.csv.tmp` streaming writes, atomic rename, static JSON I/O in `OutputManager`.
 - Week 3: Implement conflict detection and logging, startup orphan detection, add unit tests.
 - Week 4: Integration tests, performance tuning, and documentation.

Next steps for implementer
 - Create `Config.cs` and `OutputManager.cs` singletons.
 - Implement `ShipStatic : IDisposable` with atomic JSON persistence on `Dispose()`.
 - Implement `IShipDayWriter`, `FileShipDayWriter`, `NullShipDayWriter`.
 - Create `ShipDataOut.cs` with `ToCsvLine()` method for serialization.
 - Set up `AisPreprocessor.Tests` NUnit project with unit tests for `Config` concurrency, `ShipStatic` contradiction handling, and `OutputManager` writer registry.

Object Ownership
- **Program** (process entry): loads `Config`, initializes logging and `OutputManager`, creates `Runner`, and is responsible for final persistence on shutdown (`Config.SaveAsync`, `OutputManager.FinalizeAllAsync`).
- **Runner** (owned by Program): enumerates inputs, schedules `Worker` tasks, owns global `CancellationTokenSource`, performs startup checks (`CheckForOrphanTmpFiles`), and coordinates orderly shutdown.
- **Worker** (one per input file): owns per-input caches and state:
  - `staticCache: Dictionary<long, ShipStatic>` — `ShipStatic` instances are created via `OutputManager.GetOrCreateStatic` but owned and disposed by the worker at worker completion.
  - per-ship buffers/counters used while streaming this input.
  - uses `IShipDayWriter` instances (obtained from `OutputManager`) but does not dispose them.
- **OutputManager** (singleton, owned by Program): owns the `writerRegistry` mapping `(mmsi,date)` → `IShipDayWriter`, is responsible for creating and finalizing writers, and provides `GetOrCreateStatic(mmsi, dryRun)` factory.
- **Config** (singleton, owned by Program): in-memory authoritative for `T0` and `dynamicDictionaries`; mutated by workers and saved on shutdown.
- **ShipStatic**: created for a given MMSI, returned to the worker; worker owns and disposes it to trigger atomic `<MMSI>.json` persistence. Literal `Unknown`, `Undefined`, or `Undefinite` values are normalized to null before contradiction checks so later real values do not raise errors.
- **IShipDayWriter / FileShipDayWriter**: instances owned by `OutputManager`, used concurrently by workers; `FinalizeAsync()` flushes and performs atomic rename; `OutputManager` removes writer from registry after finalize.
