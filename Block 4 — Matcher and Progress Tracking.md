# Block 4 — Matcher and Progress Tracking

Nov 24, 2026 · @Tymur

Plan for MVP build order block 4 in *Bus ETA Service — Architecture*: match each live vehicle to one scheduled trip, track its distance d along the trip's pattern, and fill engine tick steps 1–4 (ingest, match and project, passages, stale and lost).

**Done when:** the match rate is logged per operator, and a matched bus's d rises monotonically on a map.

## Where things stand

The data side is ready; the engine side is all stubs.

- **Stubs:** `LineOriginTimeMatcher.Match` throws, and `Engine.Apply` only computes feed lag. `_tracks` is never touched and the snapshot's `Vehicles` list is always empty, so `/v1/vehicles` returns nothing and `/healthz` reports no matched ratio.
- **Ready from Block 3:**
  - `Network.TripsByOrigin`, keyed by (operator, line, origin stop, origin departure as a UTC instant). Lookup needs no service-date arithmetic, and the D−1 tails and D+1 early runs are already in it.
  - `Polylines.Project` in Domain, with a forward floor (`minAlongMeters`) and the earliest-within-tolerance rule for loops.
  - `Pattern.StopDistances`, and `TravelDirections.FromSiri` / `FromGtfs`.
  - `VehicleTrack`, `TrackState`, `TripProgress`, `StopPassage` and `VehicleView` already exist in Domain.
- **What the audits proved (Blocks 2 and 3):**
  - The key is present on 97.9% of York pings. Where the origin is in `stops.txt`, it hits exactly one trip 100% of the time, and never several.
  - **Misses** are all origins missing from GTFS: YCST's 9-character West Yorkshire codes (3 of 12 keyed pings) and EYMS (1 of 5).
  - **No key:** 2 of KJTR's 12 vehicles never send an aimed departure.
  - **Direction:** SIRI `inbound` is `direction_id` 1 and `outbound` is 0. `clockwise` (KJTR) has no GTFS equivalent.
  - **Journey and block refs** never join (0%). Don't use them.
  - **Stale vehicles:** about 70% of the vehicles each poll lists are hours old.
  - **Repeats:** 80% of ping rows repeat one already seen, because vehicles report about every 29 s and we poll every 15 s.
- **Gaps:**
  - `Project` has no upper bound on the window and no bearing check.
  - `Pattern` doesn't keep its cumulative distances, so they would be recomputed on every projection.
  - `ITripMatcher` returns only `TripRef?`, so the engine can't tell "no key" from "ambiguous" when it counts outcomes.
  - Every audit so far is one evening poll or 20 off-peak minutes. Nothing has been measured at daytime peak.

## Steps

Seven steps. Step 0 gets daytime data, steps 1–5 build the matcher and tracker, and step 6 is the done check.

### 0. Capture a daytime archive

Keep the poller running through one weekday morning peak (07:00–10:00), then rerun `join-audit <archiveDir> <zip> --date <day>` on it.

- **Why:** the tracker thresholds are tuned by replaying this archive, and the join numbers so far come from 98 pings.
- **Record:** the join outcome per operator, the fresh-vehicle share at peak, and any `Several` hits.
- **Go/no-go:** if any operator has under 90% single hits among pings whose origin is known, look at why before building on the key.

### 1. Domain and geometry changes

Small, but they touch shared types.

- **`Pattern`:** add `double[] Cumulative`, the distance to each polyline vertex. `NetworkBuilder` already computes it inside `StopDistances`, so keep it instead of throwing it away.
- **`Polylines.ProjectWindow`:** a new overload taking `minAlongMeters`, `maxAlongMeters` and an optional bearing.
  - It skips segments that end before the window or start after it.
  - When a bearing is given, it rejects segments whose heading differs by more than 90°. A missing bearing means the bus is stopped (Block 2, Finding 4), so it skips the check rather than failing.
  - `Project` stays as it is, because the loader uses it.
- **`Network.TripsByLineDeparture`:** a second index, (operator, line, origin departure instant) → trips, which ignores the origin. It is the fallback for origins missing from GTFS. Build it in `NetworkBuilder` next to `TripsByOrigin`.
- **`ITripMatcher`:** return a `MatchResult(TripRef? Trip, MatchOutcome Outcome)`, where the outcome is one of `Matched`, `MatchedByLineTime`, `NoKey`, `NoTrip`, `Ambiguous` or `OffPattern`. The seam keeps its shape. Only the stub implements it today, and the counters in step 5 need the reason.
- **`VehicleView`:** add `TripId?` and `DistanceAlongMeters?`, and pass them through `VehiclePropertiesDto`, so the map and the done check can see the match.
- **`VehicleTrack`:** add `PatternId?`, `LastProjectedAt`, `MatchedKey?` (the key it was matched on) and `ConsecutiveOffRoute`, which replaces the existing `OffRoutePings`.

### 2. Matcher (`LineOriginTimeMatcher`, Engine)

A lookup plus tie-breaking, as Block 3 intended.

1. **No key:** if the ping has no line or no aimed departure, the outcome is `NoKey`.
2. **Reuse:** if `prior` is matched on the same key (line, origin, aimed departure), return its trip unchanged. A bus keeps its key for the whole trip, so after the first ping matching costs nothing.
3. **Primary:** look up `TripsByOrigin` at the exact instant, then at ±60 s if that finds nothing. Try `Line`, then `PublishedLineName` when it differs (they have always been equal so far).
4. **Fallback:** when the origin isn't in `Network.Stops`, look up `TripsByLineDeparture` at the same instants. The outcome is `MatchedByLineTime`.
5. **Tie-break when there are several candidates:**
   - First keep the candidates whose direction matches the ping's (`FromSiri`; ignored when null).
   - Then keep those whose pattern passes within 150 m of the ping.
   - One left means a match; more than one is `Ambiguous`.
6. **Sanity check on every new match:** the ping must lie within 150 m of the trip's pattern (a whole-line `Project`). If it doesn't, the outcome is `OffPattern` and there is no match. This guards against a wrong key, such as a bus still broadcasting its previous trip.

The matcher is pure. It doesn't know about other vehicles, so the engine resolves two vehicles claiming one trip (step 4).

### 3. Progress tracker (`ProgressTracker`, Engine)

Pure functions of (track, ping, trip, pattern, options) that return the new d, the offset and the stops crossed. The engine applies the result. Thresholds live in `TrackingOptions`, a record with defaults so replay can tune them.

| Parameter | Start value | Source |
| --- | --- | --- |
| Window behind the last d | 50 m | Architecture |
| Window ahead | 25 m/s × Δt + 100 m | Architecture |
| Off-route distance | 75 m | Architecture |
| Bearing tolerance | 90° | Architecture |
| Backward jitter allowed | 30 m | Architecture |
| Off-route pings to unmatch | 5 | Architecture |
| Seed window around the scheduled d | ±3 km | New; tuned by replay |
| Stale / lost | 120 s / 180 s | Architecture |
| Drop on arrival when older than | 120 s | Block 2, Finding 2 |
| Lost track eviction | 30 min | New; bounds memory |

- **First ping after a match (seeding):**
  - Interpolate the scheduled d at `RecordedAt` from the trip's stop times and `StopDistances`: 0 before the first departure, the end after the last arrival.
  - Project within ±3 km of that seed. If nothing is within 75 m, fall back to the whole line.
  - This settles which end of a circular route the bus is at, where origin equals destination (the architecture's rule).
- **Later pings:** project within [d − 50, d + 25·Δt + 100], with the bearing check. Δt is the gap in `RecordedAt` between pings, never fetch time.
- **Backward moves:** d never decreases. A projection up to 30 m behind is jitter, so d stays put. One more than 30 m behind is ignored and counted. Stored d is therefore monotonic by construction, and step 6 checks the raw projections rather than d.
- **Off-route:**
  - More than 75 m from every segment in the window means an off-route ping: d stays and the counter rises.
  - Five in a row set the state to `OffRoute` and clear the trip, so the next ping re-matches from scratch.
  - Any on-route ping resets the counter.
- **End of trip:** once d is within 30 m of the last stop, the track stays matched at the end. It is re-matched when the ping's key changes, which is the next trip in the vehicle's block. Block chaining is target work.

### 4. Engine tick, steps 1–4 (`Engine.Apply`)

- **Ingest:**
  - Group the batch by vehicle and sort each group by `RecordedAt`.
  - Drop pings that aren't newer than the track's last one: these are the 80% repeats.
  - Drop pings more than 60 s ahead of `now`.
  - Drop pings more than 120 s older than `now`. They never create or advance a track, so the hours-old listed vehicles never appear.
- **Match and project:**
  - Unmatched, `OffRoute` or `Lost` tracks call the matcher, and so do matched tracks whose key has changed.
  - A new match resets d and seeds it.
  - **Trip claimed twice:** if another fresh track already holds the trip, the first holder keeps it, and the newcomer stays unmatched under the outcome `TripTaken`. Swapping on every ping would make the board flap.
- **Passages:**
  - For each stop whose distance lies in (previous d, new d], emit a `StopPassage`, with its time interpolated by distance between the two pings' `RecordedAt`.
  - `Interpolated` is false when one of the two pings lies within 30 m of the stop, and true otherwise.
  - The first ping after a match emits nothing, because the stops before the seed weren't observed.
  - The passages flow into the existing writer channel and `SqlitePassageSink`.
- **Lifecycle:**
  - After the batch, any track whose last ping is more than 120 s old is `Stale`; more than 180 s old, it is `Lost` and loses its trip.
  - A ping on a stale track resumes it on the same trip. A lost track re-matches, which normally finds the same trip.
  - Lost tracks are evicted after 30 minutes.
- **Snapshot:** one `VehicleView` per track that isn't lost, with its state, trip and d. `DeparturesByStop` stays empty until Block 5, and the predictor isn't called.
- **Tick result:** `TickResult` gains a `MatchStats` value: per-operator counts for this tick (see step 5).

### 5. Counters and observability

- **Per operator, per tick:**
  - fresh pings, repeats dropped, stale-on-arrival dropped, future dropped;
  - for each new match attempt, its outcome (`Matched`, `MatchedByLineTime`, `NoKey`, `NoTrip`, `Ambiguous`, `OffPattern`, `TripTaken`);
  - off-route pings, unmatches, backward jumps over 30 m, and passages emitted.
- **`EngineService`** adds the per-tick stats together and logs one structured line per operator each minute, timed by `TimeProvider`, as the architecture specifies. The match rate is matched vehicles over fresh vehicles with a key.
- **`/healthz`:** `MatchedRatio` starts working as soon as the snapshot has vehicles. Add a per-operator `{ vehicles, matched }` breakdown.
- **`/v1/vehicles`:** properties gain `tripId` and `distanceAlong`.

### 6. Track audit and map check (the done check)

Add a `track-audit` subcommand to Replay, next to `join-audit`:

```text
BusDepartureBoard.Replay track-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd [--vehicle OP:REF ...] [--out dir]
```

- It feeds each archived response through the real parser and `Engine.Apply(batch, fetchedAt)`. The engine takes `now` as an argument, so this needs no fake clock and no Block 7 replay source, and it runs the same code as live.
- **Report per operator:**
  - the match rate and the outcome breakdown;
  - raw backward jumps over 30 m per 100 matched pings;
  - the off-route rate and unmatches per vehicle-hour;
  - the median and p90 offset from the pattern.
- **For each `--vehicle`** (default: the five longest matched tracks), it writes one self-contained HTML page with a Leaflet map. The page shows:
  - the pattern polyline;
  - the raw pings, coloured by time;
  - the snapped point at d for each ping;
  - a small chart of d against time.
- **Pass:**
  - On the map, the snapped points follow the bus along the right road.
  - d against time is a rising staircase: flat at stops, never stepping back.
  - Raw backward jumps over 30 m stay under 1 per 100 pings.
  - Every operator with a key has a match rate of at least 95%, apart from the known missing origins.
- **Live smoke check:** run the AppHost at peak. `/healthz` should show a matched ratio near the replay figure, and `/v1/vehicles` matched vehicles with a rising `distanceAlong`.

## Tests to add

All in `BusDepartureBoard.Engine.Tests`, apart from the geometry tests, which go wherever the existing `Polylines` tests live. Use small hand-built networks: a straight line, an L-shape and a loop.

- **Geometry (`ProjectWindow`):**
  - the window's lower and upper bounds are respected;
  - a segment facing the wrong way is rejected, while a missing bearing skips the check;
  - a loop resolves to the window, not the earliest pass.
- **Matcher:**
  - an exact hit;
  - a hit at ±60 s, and a miss at +61 s;
  - the `PublishedLineName` fallback;
  - an unknown origin falls back to line and time;
  - direction breaks a tie, and a remaining tie is `Ambiguous`;
  - a ping 200 m from the pattern is `OffPattern`;
  - a prior track with the same key is reused without a lookup;
  - a missing aimed departure is `NoKey`.
- **Tracker:**
  - seeding at the scheduled d;
  - the right end of a circular route;
  - the forward window grows with Δt;
  - 20 m backward keeps d, and 200 m backward is ignored and counted;
  - five off-route pings unmatch, and an on-route ping resets the counter;
  - d stops at the end of the pattern.
- **Engine:**
  - repeated pings are dropped;
  - future pings and stale-on-arrival pings are dropped and create no track;
  - stale at 121 s, lost at 181 s, evicted after 30 minutes;
  - a stale track resumes on the same trip;
  - passages for two stops crossed between two pings, with times interpolated by distance;
  - no passages on the first ping after a match;
  - a key change re-matches;
  - a trip claimed twice gives `TripTaken`;
  - `VehicleView` carries the trip and d.
- **Replay:** `track-audit` over a small fixture archive (a few consecutive responses) gives the expected counts.

## Decisions and next actions

- [+] **Matcher seam:** confirm changing `ITripMatcher` to return `MatchResult`, which adds the outcome. The alternative is keeping `TripRef?` and having the engine guess the outcome, which loses `Ambiguous` against `NoTrip`.
- [+] **d never decreases:** confirm. The architecture allows d to move back up to 30 m; holding it still instead makes passages and the done check simpler, at a cost of under 30 m of accuracy.
- [+] **Passages in Block 4:** confirm. Detecting stops crossed falls out of tracking, and the sink already exists. Block 8 then only adds the evaluation.
- [+] **KJTR vehicles with no aimed time:** leave them unmatched (shown on the map, no ETA). Spatial-temporal matching stays target work.

**Not in Block 4:** the predictor, live ETAs and the board's live-and-schedule merge (Block 5); the vehicle map in the Blazor app (Block 6); the replay source with a fake clock (Block 7); the evaluation number (Block 8); spatial-temporal matching, block chaining and the per-operator cascade (target).

## Risks

| Risk | Effect | Mitigation |
| --- | --- | --- |
| A bus broadcasts its next trip's key while still finishing the last one | A wrong match, or it projects at d = 0 for a few minutes | The 150 m pattern check at match time. Off-route unmatching catches the rest |
| The line-and-time fallback matches the wrong direction | Wrong ETAs for YCST and EYMS | The direction tie-break and the pattern check. Measure the fallback's share separately in `track-audit` |
| Shapes missing on 6% of York trips (straight lines between stops) | Larger offsets on corners; false off-route pings | Report offsets per operator. If needed, raise the off-route distance for patterns with no shape |
| Thresholds tuned on one morning | Behaviour drifts in the evening or in summer | Rerun `track-audit` on new archive days; the thresholds are config, not code |
| A process left running past 06:00 the next day | Nothing matches, because the network has no trips for the new date | Known MVP limit. Restart daily after 05:30 |
