-- A route that serves a stop twice passes it twice on one trip; the call's index in the trip's stops tells the two
-- passages apart. Null for rows written before this column existed.
ALTER TABLE stop_passages ADD COLUMN stop_index INTEGER;

-- 001 allowed only 'live' and 'schedule', but a departure's time can also be inferred from the bus waiting to run it.
-- SQLite cannot change a CHECK in place, and nothing has written to this table yet, so it is recreated.
DROP TABLE predictions;

CREATE TABLE predictions (
    id              INTEGER PRIMARY KEY,
    made_at_ms      INTEGER NOT NULL,
    trip_id         TEXT    NOT NULL,
    service_date    TEXT    NOT NULL,
    stop_atco       TEXT    NOT NULL,
    stop_index      INTEGER,
    predicted_at_ms INTEGER NOT NULL,
    horizon_seconds INTEGER NOT NULL,
    source          TEXT    NOT NULL CHECK (source IN ('live', 'inferred', 'schedule'))
);

CREATE INDEX ix_predictions_trip_stop ON predictions (trip_id, service_date, stop_atco);
CREATE INDEX ix_predictions_made_at ON predictions (made_at_ms);
