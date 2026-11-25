# BusDepartureBoard

A .NET service that turns live bus positions from the UK [Bus Open Data Service](https://data.bus-data.dft.gov.uk/) (BODS) into departure predictions at stops. It works in four steps:

1. Match each bus to a trip in the timetable.
2. Track how far along the route it is.
3. Predict when it reaches each stop still ahead of it.
4. Serve a departure board for each stop.

The MVP covers York, every operator inside a bounding box. It predicts with the timetable plus the bus's current delay. Each component sits behind an interface, so a better predictor (per-link Kalman filters) or a wider area can replace the current implementation without changing the other components.

## How it works

```text
BODS SIRI-VM ──► PollerService ──► raw archive (gzip, data/raw)
  (every 15 s)        │
                      ▼  PingBatch channel
BODS GTFS zip ──► EngineService ── match ─► track ─► predict ─► DepartureSnapshot
 + NaPTAN stops       │                                              │
                      ▼  StopPassage channel                         ▼
              PassageWriterService ──► SQLite (data/buseta.db)   /v1 API ◄── Blazor web board
```

- **Positions** come from the BODS SIRI-VM datafeed, filtered to the scope bounding box. The raw response is archived before it is parsed, so any run can be replayed later.
- **Timetables** come from the BODS Yorkshire regional GTFS zip. It is downloaded and cached at startup, then filtered to the trips that touch the scope. Stop details (indicator, street, locality) come from NaPTAN.
- **Matching** pairs a bus with a trip by line, origin stop and origin aimed departure (±1 min). A bus whose match is ambiguous or fails still appears on the map but gets no ETA, because a wrong live time is worse than a scheduled one.
- **Prediction** applies the bus's current delay to the timetable for each stop still ahead. An early bus is assumed to wait at the next timing point. A bus waiting at its terminus can be *inferred* onto its next trip.
- **Degradation**: a bus with no ping for 120 s is stale, and its departures fall back to scheduled times labelled `schedule`, so a stopped feed never leaves a live time frozen on the board.

## Repository layout

| Project | Role |
| --- | --- |
| `BusDepartureBoard.Domain` | Canonical types (`VehiclePing`, `Network`, `Trip`, `StopEta`, `ServiceTime`, …), seam interfaces and options. No dependencies. |
| `BusDepartureBoard.Engine` | Trip matcher, progress tracker, `ScheduleDelayPredictor`, board building, snapshot and network holders. No I/O. |
| `BusDepartureBoard.Bods` | SIRI-VM source and streaming parser, GTFS cache and loader, NaPTAN cache. |
| `BusDepartureBoard.Storage` | Gzip raw archive, SQLite database, numbered migrations, passage sink. |
| `BusDepartureBoard.ApiService` | Backend host: the three hosted services and the minimal HTTP API. |
| `BusDepartureBoard.Web` | Blazor frontend: stop search and departure board. |
| `BusDepartureBoard.Replay` | Console tool for offline audits over the raw archive. |
| `BusDepartureBoard.AppHost` | Aspire orchestration for `apiservice` and `webfrontend`. |
| `BusDepartureBoard.ServiceDefaults` | Aspire shared defaults: telemetry, health checks, resilience. |
| `tests/` | xUnit test projects for ApiService, Bods, Engine, Replay and Storage. |

## Getting started

### Prerequisites

- .NET SDK 11 (`net11.0`)
- A free BODS API key from <https://data.bus-data.dft.gov.uk/>. Without a key the service still starts and loads timetables, but it does not poll positions.

### Run with Aspire

Store the key as a user secret for the AppHost:

```sh
dotnet user-secrets set "Parameters:bods-api-key" "<your key>" --project BusDepartureBoard.AppHost
```

Then start everything:

```sh
dotnet run --project BusDepartureBoard.AppHost
```

If no key is stored, the Aspire dashboard asks for it. The dashboard links to the web frontend and the API.

On first start the API downloads the Yorkshire GTFS zip, which is about 230 MB, so the first load takes a while. Runtime data goes under `BusDepartureBoard.ApiService/data/` (git-ignored):

| Path | Contents |
| --- | --- |
| `data/raw/` | Hourly gzip archive of every SIRI-VM response, kept 30 days |
| `data/gtfs/` | Cached GTFS zip |
| `data/naptan/` | Cached NaPTAN CSVs |
| `data/buseta.db` | SQLite database (WAL mode) holding stop passages |

### Run the API alone

```sh
dotnet user-secrets set "BusEta:Bods:ApiKey" "<your key>" --project BusDepartureBoard.ApiService
dotnet run --project BusDepartureBoard.ApiService
```

The API listens on `http://localhost:5366`. `BusDepartureBoard.ApiService/BusDepartureBoard.ApiService.http` has ready-made requests.

### Test

```sh
dotnet test BusDepartureBoard.slnx
```

`RealGtfsTests` runs against a real zip at `data/gtfs/yorkshire.zip` (the `GtfsCacheFile` the API is configured with) in the repo root when that file exists. Without it, the test logs a message and passes.

## API

All times are UTC ISO 8601, and the client formats them.

| Endpoint | Returns |
| --- | --- |
| `GET /v1/stops?q={text}` | Stops in scope whose name, ATCO code, indicator, street or locality matches |
| `GET /v1/stops?near={lat},{lon}` | Stops in scope, nearest first |
| `GET /v1/stops/{atco}/departures?window=60` | Upcoming departures, live and scheduled merged. `window` is in minutes and is capped at the 60-minute board horizon. Supports `ETag` / `If-None-Match`. |
| `GET /v1/vehicles?bbox={w},{s},{e},{n}` | Live vehicles as GeoJSON, with match state and delay |
| `GET /healthz` | Feed status, feed lag, last tick, matched ratio, live share, per-operator counts, network version and GTFS file date |
| `GET /v1/stops/{atco}/timetable?date=yyyy-MM-dd` | Development only: the full scheduled day at a stop, for comparing with a published timetable |

Each departure has a `source`:

- `live`: a matched bus is running the trip.
- `inferred`: a bus waiting at the terminus is expected to run the trip next.
- `schedule`: no live data for the trip.

Clients that only know `live` and `schedule` should treat `inferred` as `schedule`. A live bus up to 2 minutes late shows its scheduled time. An early bus always shows its real time, so riders don't miss it.

## Configuration

Scope and tuning live in configuration, not code. Everything is under the `BusEta` section of `BusDepartureBoard.ApiService/appsettings.json`:

| Section | Notable keys |
| --- | --- |
| `BusEta:Scope` | `BoundingBox` (`MinLat`/`MaxLat`/`MinLon`/`MaxLon`), `Operators` (comma-separated NOCs or `*`), `TimeZone` (required, for example `Europe/London`) |
| `BusEta:Bods` | `BaseUrl`, `PollSeconds`, `MaxBackoff`, `GtfsUrl`, `GtfsCacheDirectory`, `GtfsCacheFile`, `NaptanUrl`, timeouts, `ApiKey` (set it through secrets or the environment, never in the file) |
| `BusEta:Archive` | `Directory`, `RetentionDays` |
| `BusEta:Database` | `Path` |
| `BusEta:Tracking` | Matcher and tracker thresholds, plus the stale and lost timers (see `TrackingOptions`) |
| `BusEta:Prediction` | Board horizon, layovers, inference and late-grace settings (see `PredictionOptions`) |
| `BusEta:BlockLinks` | How a trip is linked to the next one its bus runs (see `BlockLinkOptions`) |
| `BusEta:Pipeline` | Channel sizes, passage batch size and log intervals (see `PipelineOptions`) |

In environment variables, use `__` in place of `:`, for example `BusEta__Bods__ApiKey`.

The web frontend has one setting of its own, `Board:TimeZone` in `BusDepartureBoard.Web/appsettings.json`: the zone it shows clock times in. Keep it the same as `BusEta:Scope:TimeZone`.

## Replay audits

`BusDepartureBoard.Replay` runs the real parser and engine over an archive with a fake clock. It reads scope and thresholds from the API's `appsettings.json`.

```sh
dotnet run --project BusDepartureBoard.Replay -- join-audit  <archiveDir|response.xml> <gtfs.zip> [--date yyyy-MM-dd]
dotnet run --project BusDepartureBoard.Replay -- track-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd [--vehicle OP:REF ...] [--out dir]
dotnet run --project BusDepartureBoard.Replay -- board-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd --stop ATCO [--stop ATCO ...] [--out dir]
dotnet run --project BusDepartureBoard.Replay -- block-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd
```

Each command also takes `--config <appsettings.json>`.

| Command | Reports |
| --- | --- |
| `join-audit` | How many pings join to a timetabled trip, per operator |
| `track-audit` | Per-vehicle tracks, with a map |
| `board-audit` | Boards rebuilt over a day, for the stops given |
| `block-audit` | How operators chain trips into blocks |

## Status

Done:

- Poller and raw archive
- Feed field audit
- GTFS loader
- Matcher and progress tracking
- Predictor and snapshot
- API and Blazor departure board

Not built yet:

- The vehicle map in the frontend
- Full archive replay (`Replay` currently runs the audits only)
- The prediction log and an MAE evaluation
- In-process timetable refresh

### Restart daily

The network loads once at startup. A process left running overnight has no trips for the new day after about 06:00. Restart it daily, after about 05:30, when BODS has published the new GTFS export.
