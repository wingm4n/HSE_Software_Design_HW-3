using Npgsql;

namespace VyshBuild.Shared;

internal static class DatabaseInitializer
{
    public static async Task InitializeAsync(NpgsqlDataSource dataSource, string schema, ILogger logger,
        CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await using NpgsqlCommand command = dataSource.CreateCommand(schema);
                await command.ExecuteNonQueryAsync(ct);
                return;
            }
            catch (NpgsqlException error) when (attempt < 3 && !ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Database initialization attempt {Attempt} failed", attempt);
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
    }

    public static NpgsqlDataSource CreateDataSource(IConfiguration config)
    {
        string connectionString = config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Set ConnectionStrings__Default before starting the service.");
        var options = new NpgsqlConnectionStringBuilder(connectionString) { Timeout = 2, CommandTimeout = 4 };
        return NpgsqlDataSource.Create(options.ConnectionString);
    }

    public static async Task CheckAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        await using NpgsqlCommand command = source.CreateCommand("SELECT 1");
        await command.ExecuteScalarAsync(ct);
    }
}
