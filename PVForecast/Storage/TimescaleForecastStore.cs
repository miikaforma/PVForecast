using Npgsql;
using NpgsqlTypes;
using PVForecast.Forecasting;

namespace PVForecast.Storage;

/// <summary>
/// Every run goes to pv_forecast_history. pv_forecast_latest holds one row per interval, the newest forecast made
/// before the interval ended, so readers do not have to search the history.
/// </summary>
public sealed class TimescaleForecastStore(NpgsqlDataSource dataSource) : IForecastStore
{
    private const string Values =
        "power_w, source, model_run_at, ghi, dni, dhi, panel_irradiance, temperature, module_temperature, wind, cloud_cover, albedo";

    private const string Columns = $"time, issued_at, {Values}";

    private static readonly string Upsert =
        $"""
         INSERT INTO pv_forecast_latest ({Columns})
         SELECT {Columns} FROM pv_forecast_history WHERE issued_at = $1 AND time >= $2 AND time <= $3
         ON CONFLICT (time) DO UPDATE SET issued_at = EXCLUDED.issued_at,
         {string.Join(", ", Values.Split(", ").Select(c => $"{c} = EXCLUDED.{c}"))}
         WHERE pv_forecast_latest.issued_at <= EXCLUDED.issued_at
         """;

    public async Task SaveAsync(ForecastRun run, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var writer = await connection.BeginBinaryImportAsync(
                         $"COPY pv_forecast_history ({Columns}) FROM STDIN (FORMAT BINARY)", cancellationToken))
        {
            foreach (var i in run.Intervals)
            {
                await writer.StartRowAsync(cancellationToken);
                await writer.WriteAsync(i.Time.UtcDateTime, NpgsqlDbType.TimestampTz, cancellationToken);
                await writer.WriteAsync(run.IssuedAt.UtcDateTime, NpgsqlDbType.TimestampTz, cancellationToken);
                await writer.WriteAsync((float)i.PowerW, NpgsqlDbType.Real, cancellationToken);
                await writer.WriteAsync(i.Source, NpgsqlDbType.Text, cancellationToken);
                if (i.ModelRun is { } modelRun)
                    await writer.WriteAsync(modelRun.UtcDateTime, NpgsqlDbType.TimestampTz, cancellationToken);
                else
                    await writer.WriteNullAsync(cancellationToken);
                foreach (var value in (double?[])
                         [
                             i.Ghi, i.Dni, i.Dhi, i.PanelIrradiance, i.Temperature, i.ModuleTemperature, i.Wind,
                             i.CloudCover, i.Albedo
                         ])
                {
                    if (value is { } v) await writer.WriteAsync((float)v, NpgsqlDbType.Real, cancellationToken);
                    else await writer.WriteNullAsync(cancellationToken);
                }
            }

            await writer.CompleteAsync(cancellationToken);
        }

        await using var upsert = new NpgsqlCommand(Upsert, connection, transaction)
        {
            Parameters =
            {
                new() { Value = run.IssuedAt.UtcDateTime },
                new() { Value = run.Intervals[0].Time.UtcDateTime },
                new() { Value = run.Intervals[^1].Time.UtcDateTime }
            }
        };
        await upsert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IssuedInterval>> GetAsync(
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset? asOf, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(asOf is null
            ? $"SELECT {Columns} FROM pv_forecast_latest WHERE time >= $1 AND time < $2 ORDER BY time"
            : $"""
               SELECT DISTINCT ON (time) {Columns} FROM pv_forecast_history
               WHERE time >= $1 AND time < $2 AND issued_at <= $3 ORDER BY time, issued_at DESC
               """);
        command.Parameters.Add(new() { Value = from.UtcDateTime });
        command.Parameters.Add(new() { Value = to.UtcDateTime });
        if (asOf is { } limit) command.Parameters.Add(new() { Value = limit.UtcDateTime });

        var result = new List<IssuedInterval>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new IssuedInterval(reader.GetFieldValue<DateTimeOffset>(1), new ForecastInterval(
                reader.GetFieldValue<DateTimeOffset>(0), reader.GetFloat(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
                reader.GetFloat(5), reader.GetFloat(6), reader.GetFloat(7), reader.GetFloat(8), reader.GetFloat(9),
                reader.GetFloat(10), reader.GetFloat(11), reader.IsDBNull(12) ? null : reader.GetFloat(12),
                reader.GetFloat(13))));
        }

        return result;
    }

    public async Task<DateTimeOffset?> GetLatestIssueAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT issued_at FROM pv_forecast_latest ORDER BY time DESC LIMIT 1");
        return await command.ExecuteScalarAsync(cancellationToken) is DateTime issued ? new DateTimeOffset(issued) : null;
    }
}
