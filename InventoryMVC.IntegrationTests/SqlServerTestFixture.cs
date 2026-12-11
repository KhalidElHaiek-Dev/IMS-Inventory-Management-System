using InventoryMVC.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class SqlServerTestFixture : IAsyncLifetime, IAsyncDisposable
{
    public const string ConnectionVariable = "INVENTORYMVC_TEST_SQLSERVER";

    private readonly string _databaseName = $"InventoryMVC_Test_{Guid.NewGuid():N}";
    private readonly string _adminConnectionString;
    private readonly DbContextOptions<ApplicationDbContext> _options;
    private bool _created;

    public SqlServerTestFixture()
    {
        var setting = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(setting))
            throw new InvalidOperationException($"Set {ConnectionVariable} to a dedicated SQL Server connection targeting master.");

        var connection = new SqlConnectionStringBuilder(setting);
        if (string.IsNullOrWhiteSpace(connection.DataSource) ||
            !string.Equals(connection.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(connection.AttachDBFilename) ||
            !string.IsNullOrWhiteSpace(connection.FailoverPartner))
        {
            throw new InvalidOperationException($"{ConnectionVariable} must specify a server and master, without a database attachment or failover partner.");
        }

        connection.Pooling = false;
        _adminConnectionString = connection.ConnectionString;
        connection.InitialCatalog = _databaseName;
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connection.ConnectionString)
            .Options;
    }

    public ApplicationDbContext CreateDbContext(params IInterceptor[] interceptors)
    {
        if (!_created)
            throw new InvalidOperationException("The disposable test database has not been created.");

        return new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>(_options)
            .AddInterceptors(interceptors).Options);
    }

    public Task InitializeAsync() => InitializeToAsync(null);

    public async Task InitializeToAsync(string? targetMigration)
    {
        await using (var connection = await OpenMasterAsync())
        {
            await using var command = connection.CreateCommand();
            // The identifier is generated internally from a fixed prefix and a GUID.
            command.CommandText = $"CREATE DATABASE [{_databaseName}]";
            await command.ExecuteNonQueryAsync();
            _created = true;
        }

        try
        {
            await using var context = CreateDbContext();
            await context.Database.OpenConnectionAsync();
            if (!string.Equals(context.Database.GetDbConnection().Database, _databaseName, StringComparison.Ordinal))
                throw new InvalidOperationException("The migration connection is targeting the wrong database.");

            await context.GetService<IMigrator>().MigrateAsync(targetMigration);
        }
        catch (Exception migrationError)
        {
            try
            {
                await DisposeAsync();
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException($"Migration and cleanup failed for {_databaseName}.", migrationError, cleanupError);
            }

            throw;
        }
    }

    public async Task DisposeAsync()
    {
        if (!_created)
            return;

        await using var connection = await OpenMasterAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            IF DB_ID(N'{_databaseName}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{_databaseName}];
            END
            """;
        await command.ExecuteNonQueryAsync();
        _created = false;
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    private async Task<SqlConnection> OpenMasterAsync()
    {
        var connection = new SqlConnection(_adminConnectionString);
        try
        {
            await connection.OpenAsync();
            if (!string.Equals(connection.Database, "master", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The provisioning connection must be in master.");

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
