using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp16;
using Medinilla.Core.Ocpp201;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Medinilla.Persistence.Tests;

internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    private const string DatabasePrefix = "medinilla_test_";

    private readonly Guid _databaseId = Guid.NewGuid();
    private readonly NpgsqlConnectionStringBuilder _serverConnection;
    private readonly IEntityModelContributor[] _contributors;
    private bool _created;
    private bool _dropped;

    private PostgresTestDatabase(string connectionString)
    {
        _serverConnection = new NpgsqlConnectionStringBuilder(connectionString);
        _contributors = LoadContributors();
        DatabaseName = DatabasePrefix + _databaseId.ToString("N");
    }

    public string DatabaseName { get; }

    public static async Task<PostgresTestDatabase?> CreateAsync()
    {
        var connectionString = PostgresTestEnvironment.ConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        var database = new PostgresTestDatabase(connectionString);
        try
        {
            await database.CreateDatabaseAsync();
            await using var context = database.CreateContext();
            await context.Database.MigrateAsync();
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }

        return database;
    }

    public MedinillaOcppDbContext CreateContext(params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<MedinillaOcppDbContext>();
        builder.UseLazyLoadingProxies();
        builder.UseNpgsql(ConnectionStringFor(DatabaseName),
            b => b.MigrationsAssembly("Medinilla.Persistence"));
        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return new MedinillaOcppDbContext(builder.Options, _contributors);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dropped)
        {
            return;
        }

        _dropped = true;
        if (!_created)
        {
            return;
        }

        if (!DatabaseName.StartsWith(DatabasePrefix, StringComparison.Ordinal)
            || !string.Equals(
                DatabaseName,
                DatabasePrefix + _databaseId.ToString("N"),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Refusing to drop a database that this fixture did not create.");
        }

        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(ConnectionStringFor("postgres"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"DROP DATABASE \"{DatabaseName}\" WITH (FORCE)",
            connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task CreateDatabaseAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionStringFor("postgres"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"CREATE DATABASE \"{DatabaseName}\"",
            connection);
        await command.ExecuteNonQueryAsync();
        _created = true;
    }

    private string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_serverConnection.ConnectionString)
        {
            Database = database,
        }.ConnectionString;

    private static IEntityModelContributor[] LoadContributors()
    {
        var services = new ServiceCollection();
        services.AddOcpp201();
        services.AddOcpp16();
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<IEntityModelContributor>().ToArray();
    }
}
