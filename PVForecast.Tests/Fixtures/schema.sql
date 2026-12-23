-- Copy of energyapp's prisma/migrations/20261223000000_pv_forecast/migration.sql, which owns the schema.
-- Update it when that schema changes.

-- PV production forecasts in 15-minute intervals, written by the PVForecast
-- service. Will replace cbase_pv_forecast.
--
-- `time` is the start of the interval, like in day_ahead_prices (CBase stamps
-- the end of the hour). Values are means over the 15 minutes that follow.
--
-- The service's login is not created here, because roles belong to the whole
-- server: see PVForecast's README.

-- Every forecast ever made; issued_at tells when.
CREATE TABLE pv_forecast_history (
    time TIMESTAMPTZ NOT NULL,
    issued_at TIMESTAMPTZ NOT NULL,
    power_w REAL NOT NULL,
    source TEXT NOT NULL,
    model_run_at TIMESTAMPTZ,
    ghi REAL NOT NULL,
    dni REAL NOT NULL,
    dhi REAL NOT NULL,
    panel_irradiance REAL NOT NULL,
    temperature REAL NOT NULL,
    module_temperature REAL NOT NULL,
    wind REAL NOT NULL,
    cloud_cover REAL,
    albedo REAL NOT NULL,
    PRIMARY KEY (time, issued_at)
);

SELECT CREATE_HYPERTABLE('pv_forecast_history', BY_RANGE('time'));

ALTER TABLE pv_forecast_history SET (
    timescaledb.compress,
    timescaledb.compress_segmentby = 'issued_at',
    timescaledb.compress_orderby = 'time'
);
SELECT add_compression_policy('pv_forecast_history', INTERVAL '14 days');

-- The newest forecast for each interval, made before that interval ended.
CREATE TABLE pv_forecast_latest (
    LIKE pv_forecast_history,
    PRIMARY KEY (time)
);

-- The same by the hour, for complete hours only.
CREATE VIEW pv_forecast_hourly AS
SELECT
    time_bucket(INTERVAL '1 hour', time) AS time,
    MIN(issued_at) AS issued_at,
    AVG(power_w)::REAL AS power_w,
    (SUM(power_w) / 4000)::REAL AS energy_kwh,
    AVG(ghi)::REAL AS ghi,
    AVG(temperature)::REAL AS temperature,
    AVG(cloud_cover)::REAL AS cloud_cover
FROM pv_forecast_latest
GROUP BY 1
HAVING COUNT(*) = 4;
