# Production install

PVForecast runs as one container next to the other loggers. It writes to tables that energyapp owns, so the database
part is done from energyapp.

## 1. Database tables

The tables come from energyapp's migration `20261223000000_pv_forecast`, which is on energyapp's `pv-forecast` branch.
In the energyapp folder, with `DATABASE_URL` in `.env` pointing at **production**:

```powershell
git switch pv-forecast
npx prisma migrate status
npx prisma migrate deploy
```

`status` should list only `20261223000000_pv_forecast` as pending. The migration only adds tables and a view, so the
running energyapp is not affected. Point `.env` back at your dev database afterwards.

Until `pv-forecast` is merged, energyapp's `main` does not know this migration. That is fine: `migrate deploy` from
`main` only applies its own pending migrations.

## 2. Database login for the service

It can only read and write the forecast tables. Still in energyapp with `.env` on production, replace the password and
run:

```powershell
"CREATE ROLE pvforecast LOGIN PASSWORD '<password>';
GRANT USAGE ON SCHEMA public TO pvforecast;
GRANT SELECT, INSERT ON pv_forecast_history TO pvforecast;
GRANT SELECT, INSERT, UPDATE ON pv_forecast_latest TO pvforecast;" | npx prisma db execute --stdin
```

To copy the tables to a local database later, also grant them to the copy login (energyapp's
`prisma/scripts_manual/remote_to_local.sql`):

```sql
GRANT SELECT ON pv_forecast_history, pv_forecast_latest TO remote_sync_reader;
```

## 3. Image

Run the **Build and push** workflow in GitHub Actions (Actions → Build and push → Run workflow), the same way as for
the loggers:

- **Version level:** `patch`, `minor` or `major` bumps the newest git tag and creates a GitHub release with the
  linux-amd64 and linux-arm64 builds. `commit` makes a test image (`<next patch>-<commit>`) without a release.
- **Specific version** overrides the level, for example `1.0.0` for the first release.

It runs the tests, publishes the app for both platforms, and pushes `miikaforma/pv-forecast:<version>` and `:latest`.
The repository needs the secrets `DOCKER_USERNAME` and `DOCKER_PASSWORD`, as in the logger repositories. A plain push
only runs the tests.

## 4. Settings

Copy `docker-compose-example.yml` to the server as `docker-compose.yml` (or into your stack file) and fill in the
environment:

- `TIMESCALEDB__CONNECTIONSTRING`: the `pvforecast` login from step 2 and the same database host the other loggers use.
- `SITE__*`: the location and the panels.
- `CALIBRATION__*`: the values from your local `calibration.json`. Leave them out to use the plain site settings, which
  the backtest found less accurate.
- `SERILOG__*`: log levels. Logs go to the console and to `./Logs/log-<date>.txt`, one file a day, the last 31 kept.

## 5. Start

```bash
mkdir -p Logs
docker compose up -d        # or: docker stack deploy -c docker-compose.yml energy
docker compose logs -f pv-forecast
```

The first forecast is written right after start-up, then every hour. The log shows it:

```
[10:44:40 INF] Stored forecast until 12/30/2026 10:00:00 +00:00 from fmi_harmonie+icon_eu+ecmwf_ifs (61.5 h), ...
```

In the database:

```sql
SELECT max(issued_at), max(time), count(*) FROM pv_forecast_latest;
```

`max(issued_at)` should be within the last hour and `max(time)` about 7 days ahead. If you publish the port,
`/health` returns 200 while the newest forecast is under 3 hours old and 503 otherwise.

## 6. energyapp

energyapp shows the new forecast once `pv-forecast` is merged and a new energyapp image is deployed. Until then the
production app keeps showing CBase. CBase keeps running either way.

## Update and rollback

- **Update:** run the workflow, then `docker compose pull && docker compose up -d` (in a stack:
  `docker service update --image miikaforma/pv-forecast:<version> <service>`).
- **Rollback:** pin the previous version (`image: miikaforma/pv-forecast:<version>`) and start it again. The tables
  don't change between versions.
- **Remove:** `docker compose down`. The tables and their history stay; energyapp's page keeps showing what was stored.
