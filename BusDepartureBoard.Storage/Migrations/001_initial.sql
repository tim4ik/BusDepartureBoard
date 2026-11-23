-- Instants are unix epoch milliseconds (UTC); service dates are 'yyyy-MM-dd'.

CREATE TABLE stop_passages (
    id           INTEGER PRIMARY KEY,
    trip_id      TEXT    NOT NULL,
    service_date TEXT    NOT NULL,
    operator     TEXT    NOT NULL,
    vehicle_ref  TEXT    NOT NULL,
    stop_atco    TEXT    NOT NULL,
    passed_at_ms INTEGER NOT NULL,
    interpolated INTEGER NOT NULL CHECK (interpolated IN (0, 1))
);

-- Evaluation joins predictions to passages on (trip, service date, stop).
CREATE INDEX ix_stop_passages_trip_stop ON stop_passages (trip_id, service_date, stop_atco);
CREATE INDEX ix_stop_passages_passed_at ON stop_passages (passed_at_ms);

CREATE TABLE predictions (
    id              INTEGER PRIMARY KEY,
    made_at_ms      INTEGER NOT NULL,
    trip_id         TEXT    NOT NULL,
    service_date    TEXT    NOT NULL,
    stop_atco       TEXT    NOT NULL,
    predicted_at_ms INTEGER NOT NULL,
    horizon_seconds INTEGER NOT NULL,
    source          TEXT    NOT NULL CHECK (source IN ('live', 'schedule'))
);

CREATE INDEX ix_predictions_trip_stop ON predictions (trip_id, service_date, stop_atco);
CREATE INDEX ix_predictions_made_at ON predictions (made_at_ms);
