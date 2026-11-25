# AGENTS.md

Guidance for coding agents working in this repo. `README.md` explains what the service does and how to run it. This file covers how to change it without breaking its design.

## Commands

```sh
dotnet build BusDepartureBoard.slnx
dotnet test BusDepartureBoard.slnx
dotnet test tests/BusDepartureBoard.Engine.Tests          # one project
dotnet test --filter "FullyQualifiedName~MatcherTests"   # one class
dotnet run --project BusDepartureBoard.AppHost            # full app (needs Parameters:bods-api-key)
```

- **The build fails with MSB3027 (file locked by `BusDepartureBoard.ApiService`)** when the app is already running, usually started by the user. Don't kill it. Ask the user to stop it, or test a project that doesn't reference ApiService.
- **SDK:** the target is `net11.0`. Nullable reference types and implicit usings are on everywhere.
- **No formatter or analyzer config.** Match the style of the surrounding code.

## Architecture rules

1. **Dependencies point inward.** `Domain` references nothing. `Engine` references only `Domain`. `Bods` and `Storage` are adapters over `Domain`. `ApiService` is the composition root. Never add HTTP, file, database or logging-sink dependencies to `Domain` or `Engine`.
2. **SIRI and GTFS stay in the adapters.** `Bods` translates feed fields into canonical types (`VehiclePing`, `Network`, `Trip`, …). No other project sees SIRI or GTFS field names.
3. **Replace parts through their seam.** The seams are `IPositionSource`, `INetworkProvider`, `ITripMatcher`, `IEtaPredictor`, `IPassageSink` and `IRawArchive` (`Domain/Abstractions.cs`). They are wired in `ApiService/Program.cs`. A new predictor or source is a new implementation plus one registration line. Don't rewrite callers.
4. **The engine never reads the clock.** Pass `now` in (`Engine.Apply(batch, now)`), or inject `TimeProvider`. Never call `DateTime.UtcNow` or `DateTimeOffset.Now` in `Engine` or `Domain`. Tests and replay use `FakeTimeProvider`.
5. **The engine has one writer.** `EngineService` is the only consumer of the bounded `PingBatch` channel and owns all mutable tracking state. Don't add locks to the engine, and don't call it from API handlers. Handlers read only the published references in `SnapshotHolder` and `NetworkHolder`, which are swapped whole and never mutated. `Engine.SetNetwork` is not thread-safe.
6. **Slow I/O stays off the tick.** Stop passages go through the second channel to `PassageWriterService`, which writes one transaction per batch.

## Domain conventions

- **Instants** are `DateTimeOffset` in UTC. **Timetable times** are `ServiceTime` (service date plus seconds from "noon minus 12 h" local time), so GTFS times past 24:00 and clock changes resolve correctly. Convert through the helpers in `Domain/ServiceTime.cs` and on `Trip` (`DepartureAt`, `ArrivalAt`, `Ref`). Don't do time-zone arithmetic yourself.
- **Identity:**
  - A vehicle is `(operator NOC, vehicle ref)`.
  - A stop is its ATCO code.
  - Trip IDs are namespaced by dataset.
- **Prefer no ETA over a wrong one.** An ambiguous match, an implausible delay (`MaxEarlyDelay`, `MaxLateDelay`) or a stale vehicle falls back to the scheduled time, labelled `schedule`. Keep that bias.
- **Thresholds go in options, not constants.** Tracking and prediction values live in `TrackingOptions` (`BusEta:Tracking`) and `PredictionOptions` (`BusEta:Prediction`), block linking in `BlockLinkOptions` (`BusEta:BlockLinks`), with the starting values as defaults. Rules every predictor must obey (plausible delay, at the origin, the shown time) live in `EtaPolicy`, not in a predictor. Replay tunes them. Add a new threshold there with a doc comment that says what it means.
  - Arrays bind by appending, not replacing. That is why `InferNextTripOperators` has no default. Keep array options null by default.
- **Scope is configuration.** Don't hard-code York, operators or URLs. Use `ScopeOptions` and `BodsOptions`.
- **Scope stops are a subset of the network's stops.** The network also holds out-of-scope stops of trips that cross the box edge. Use `network.ScopeStops` or `GetScopeStops()` for anything user-facing.

## Storage

- **SQLite** is accessed through plain `Microsoft.Data.Sqlite` with hand-written SQL. No ORM.
  - The database runs in WAL mode.
  - Instants are stored as unix epoch milliseconds, and service dates as `yyyy-MM-dd` text.
- **Schema changes** are numbered files in `BusDepartureBoard.Storage/Migrations/` (`001_initial.sql`, then `002_…`), embedded as resources and applied by `SqliteMigrator` against `PRAGMA user_version`. **Never edit a migration that has shipped. Add the next number.**
- **The raw archive** (`GzipRawArchive`) is the only data that can't be rebuilt. Don't change its record format without keeping old files readable.

## API

- **Endpoints** live in `ApiService/Endpoints/`: one static class per area, mapped from `ApiEndpoints.MapBusEtaApi`. Wire records are in `Dtos.cs`.
- **Development-only endpoints** go in `DevEndpoints`.
- **The JSON shape is a contract.** The Blazor app and a planned Flutter client both read it.
  - Times are UTC ISO 8601.
  - `source` is one of `live`, `inferred` or `schedule`.
  - Add fields freely. Don't rename or remove any.
- **`/healthz`** is the service's own status endpoint. `/health` and `/alive` come from Aspire `ServiceDefaults` and are mapped in Development only.

## Tests

- **Framework:** xUnit 2. It can't skip a test at runtime, so a test that needs local data, such as `RealGtfsTests`, writes a message and returns.
- **Naming:** a test name is a sentence with underscores: `A_bus_up_to_two_minutes_late_shows_its_scheduled_time_and_an_early_bus_keeps_its_own`.
- **Fixtures:**
  - `tests/BusDepartureBoard.Engine.Tests/TestNetwork.cs` builds synthetic networks.
  - `tests/BusDepartureBoard.Bods.Tests/MiniGtfs.cs` writes small GTFS zips.
  - `Fixtures/bods-york-real.xml` is a captured SIRI-VM response.
  - `ApiFactory` hosts the API in memory.
- **Internals:** test projects see the internals of their target through `InternalsVisibleTo`. Testing `internal` members directly is fine.
- **New behaviour** in `Engine` or `Bods` needs tests. Engine logic is pure, so test it with a synthetic network and explicit timestamps, not the real clock.

## Comments and style

- **Comments explain why.** Look at `PredictionOptions` or `EtaPolicy.ShownTime` for examples. Write full sentences and keep them current when behaviour changes.
- **Options are records** with `init` properties and defaults. Domain types are immutable where they can be.
- **Folders group a project by area, and namespaces follow folders.** For example, `Engine/Tracking` is `BusDepartureBoard.Engine.Tracking`. Put a new file in the folder of its area, and mirror that folder in its test project. `Engine.cs`, `Engine.Boards.cs` and `MatchStats.cs` stay at the root of `Engine` because the whole tick uses them.
- **Local data is ignored by git.** Don't commit anything under `data/`, or the untracked design notes in the repo root (`Block N — *.md`, `Bus ETA Service — Architecture.md`, `*.yml`).

## Git

- **Branches:** work on a feature branch and open PRs against `master`.
- **Commit subjects** are short, lowercase and imperative, for example `predict departure times at stops`.
- **Secrets:** never commit a BODS API key. It belongs in user-secrets or the `BusEta__Bods__ApiKey` environment variable.
