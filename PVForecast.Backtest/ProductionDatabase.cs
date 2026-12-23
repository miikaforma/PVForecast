using Npgsql;

namespace PVForecast.Backtest;

/// <summary>Reads measurements and old CBase forecasts. Every session is read-only.</summary>
public sealed class ProductionDatabase(string connectionString) : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString)
    {
        Options = "-c default_transaction_read_only=on",
        GssEncryptionMode = GssEncryptionMode.Disable
    });

    /// <summary>
    /// Mean AC power (W) per 15 minutes. The inverter is read every 30 seconds; intervals with less than two thirds of
    /// the readings, or with any fault or corrupted reading, are left out.
    /// </summary>
    public Task<Dictionary<DateTimeOffset, double>> GetProductionAsync() => ReadAsync(
        """
        SELECT TIME_BUCKET('15 minutes', time), AVG(output_power_active)
        FROM solarman_inverter_data
        GROUP BY 1
        HAVING COUNT(output_power_active) >= 20
           AND BOOL_AND(COALESCE(operating_state, 2) IN (0, 1, 2) AND output_power_active BETWEEN 0 AND 100000 AND COALESCE(fault1, 0) = 0 AND COALESCE(fault2, 0) = 0
               AND COALESCE(fault3, 0) = 0 AND COALESCE(fault4, 0) = 0 AND COALESCE(fault5, 0) = 0)
        """);

    /// <summary>CBase power (W) by the start of the hour. CBase itself stamps the end.</summary>
    public Task<Dictionary<DateTimeOffset, double>> GetCBaseAsync() =>
        ReadAsync("SELECT time - INTERVAL '1 hour', pv_po FROM cbase_pv_forecast WHERE pv_po IS NOT NULL");

    private async Task<Dictionary<DateTimeOffset, double>> ReadAsync(string sql)
    {
        await using var command = _dataSource.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new Dictionary<DateTimeOffset, double>();
        while (await reader.ReadAsync()) result[reader.GetFieldValue<DateTimeOffset>(0)] = reader.GetDouble(1);
        return result;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
