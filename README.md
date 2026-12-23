# PVForecast

Forecasts the output of a home PV system in 15-minute intervals, 7 days ahead, from free weather data. Updates hourly,
stores every forecast in TimescaleDB and serves them over HTTP.

## API

`GET /api/v1/forecast`

| Parameter    | Default           | Meaning                                                        |
|--------------|-------------------|----------------------------------------------------------------|
| `from`       | now               | First interval, rounded down to the resolution                 |
| `to`         | `from` + 7 days   | End of the range, exclusive                                    |
| `resolution` | `PT15M`           | `PT15M` or `PT1H`                                              |
| `asOf`       |                   | Return the forecast as it was known at this time               |

Times are UTC interval **starts**, like electricity prices. (CBase stamps the end of the hour.) `powerW` is the mean AC
power and `energyKwh` the energy of the interval. `/health` returns 503 when the newest forecast is over 3 hours old.
The API description is at `/openapi/v1.json`. There is no login: keep the service inside the home network.

## Setup

For a production install with Docker Compose see [docs/production-install.md](docs/production-install.md).

1. The tables belong to `energyapp` (migration `20261223000000_pv_forecast`): run `npx prisma migrate deploy` there.
   Then create a login for the service in `psql`. It can only touch the forecast tables:

   ```sql
   CREATE ROLE pvforecast LOGIN;
   GRANT USAGE ON SCHEMA public TO pvforecast;
   GRANT SELECT, INSERT ON pv_forecast_history TO pvforecast;
   GRANT SELECT, INSERT, UPDATE ON pv_forecast_latest TO pvforecast;
   \password pvforecast
   ```

2. Configure the service. In Docker use environment variables with `__` in place of `:`.

| Setting                         | Meaning                                                    |
|---------------------------------|------------------------------------------------------------|
| `TimescaleDB:ConnectionString`  | `Host=...;Username=pvforecast;Password=...;Database=...`   |
| `TimescaleDB:Enabled`           | `false` keeps forecasts in memory only, for trying it out  |
| `Site:Latitude`, `Site:Longitude` | Location. Rounded to about 1 km in weather requests      |
| `Site:PanelQty`, `Site:PanelOutputW` | Number of panels and nameplate power of one           |
| `Site:Slope`                    | Degrees from horizontal                                    |
| `Site:Azimuth`                  | Degrees clockwise from north; 180 is south                 |
| `Site:InverterCapacityKw`       | Largest AC output in **kW**; leave out for no limit        |
| `Site:SystemLossPercent`        | Wiring, inverter, soiling. Default 8, an estimate          |
| `Site:PanelHeight`              | Metres above ground, for wind cooling. Default 5           |

```
docker build -t pvforecast .
docker run -p 8080:8080 --env-file site.env pvforecast
```

For local runs keep the values in user secrets (`dotnet user-secrets --project PVForecast set "Site:Slope" 30`) and
start with `dotnet run --project PVForecast`.

## Tables

- `pv_forecast_latest`: one row per 15 minutes, the newest forecast made before the interval ended
- `pv_forecast_hourly`: the same by the hour (a view)
- `pv_forecast_history`: every forecast ever made, by `issued_at`

## How it works

Radiation is the average of the weather models that cover each hour: FMI HARMONIE (about 2.5 days, or MET Nordic if FMI
is down), ICON-EU (5 days) and ECMWF. Their cloud errors partly cancel out. The panel model follows [FMI's open PV forecast package](https://github.com/fmidev/fmi-open-pv-forecast-packaged),
plus system losses, an inverter limit and obstacles that block direct sun.

## Calibration and backtest

`PVForecast.Backtest` compares past forecasts with measured production and with CBase, and finds the losses, panel angles
and obstacles that explain the difference. It reads `Backtest:ConnectionString` from user secrets and never writes to
the database. Every score is for a period that its calibration has not seen.

```
dotnet run -c Release --project PVForecast.Backtest -- --save
cat calibration.json | dotnet user-secrets --project PVForecast set
```

`--save` writes `calibration.json`, which the second command loads into the local service. In Docker set
`Calibration__SystemLossPercent`, `Calibration__Slope`, `Calibration__Azimuth` and `Calibration__Horizon`.
`Calibration:Enabled` set to `false` returns to the plain site settings. The angles are the ones that explain the
production best, and can differ from the real roof.

Limitations:

- No free source has 15-minute radiation for Finland. Hourly values are spread along the path of the sun, so sunrise,
  sunset and panel angle are right for each quarter, but passing clouds are not visible.
- Snow on the panels is not modelled yet.
- The backtest uses MET Nordic in place of FMI, because FMI does not publish old forecasts.

## Development

`dotnet test` needs Docker for the TimescaleDB tests (`TIMESCALE_IMAGE` selects another image). The model is tested
against values from pvlib and FMI's package, generated by `tools/generate_reference.py`.

## Data and licences

- Weather: [FMI open data](https://en.ilmatieteenlaitos.fi/open-data) (CC BY 4.0) and
  [Open-Meteo](https://open-meteo.com/) (CC BY 4.0; the free service is for non-commercial use only)
- Model: FMI open PV forecast package (MIT); Perez-Driesse coefficients from [pvlib](https://github.com/pvlib/pvlib-python) (BSD-3)
