using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class PurchaseIntegrityMigrationTests
{
    private const string Previous = "20261208180051_AddSaleRowVersion";

    [Fact]
    public async Task Upgrade_PreservesLegacyDataAndEnforcesTrustedConstraints()
    {
        await using var fixture = new SqlServerTestFixture();
        await fixture.InitializeToAsync(Previous);
        await using var context = fixture.CreateDbContext();
        await context.Database.ExecuteSqlRawAsync("""
            DECLARE @now datetime2 = SYSUTCDATETIME();
            INSERT INTO Purchases (CreateDate, UpdateDate, PurchaseDate, Quantity, UnitPrice, Description)
            VALUES (@now, @now, @now, 2, 5, N'Legacy');
            INSERT INTO Stocks (CreateDate, UpdateDate, Quantity) VALUES (@now, @now, 0);
            """);
        var migrator = context.GetService<IMigrator>();
        var sql = migrator.GenerateScript(Previous);
        Assert.Contains("ADD [RowVersion] rowversion NOT NULL", sql);
        Assert.Contains("CREATE UNIQUE INDEX [IX_Purchases_CreationUserId_CreationKey]", sql);
        Assert.Contains("CHECK ([Quantity] >= 0)", sql);
        Assert.DoesNotContain("NOCHECK", sql, StringComparison.OrdinalIgnoreCase);
        Assert.False(context.Database.HasPendingModelChanges());
        await RunRolloutCheckAsync(context, "pre");
        await Assert.ThrowsAsync<SqlException>(() => RunRolloutCheckAsync(context, "post"));
        await migrator.MigrateAsync();
        await RunRolloutCheckAsync(context, "post");
        await Assert.ThrowsAsync<SqlException>(() => RunRolloutCheckAsync(context, "pre"));

        var purchase = await context.Purchases.SingleAsync();
        Assert.Equal((2m, 5m, "Legacy"), (purchase.Quantity, purchase.UnitPrice, purchase.Description));
        Assert.Null(purchase.CreationKey);
        Assert.Equal(8, purchase.RowVersion.Length);
        var trusted = await context.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS [Value] FROM sys.check_constraints
            WHERE parent_object_id = OBJECT_ID(N'dbo.Stocks')
              AND name = N'CK_Stocks_Quantity_Nonnegative' AND is_not_trusted = 0 AND is_disabled = 0
            """).SingleAsync();
        Assert.Equal(1, trusted);
        var index = await context.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS [Value] FROM sys.indexes
            WHERE object_id = OBJECT_ID(N'dbo.Purchases')
              AND name = N'IX_Purchases_CreationUserId_CreationKey'
              AND is_unique = 1 AND has_filter = 1 AND is_disabled = 0
            """).SingleAsync();
        Assert.Equal(1, index);
        var failure = await Assert.ThrowsAsync<SqlException>(() =>
            context.Database.ExecuteSqlRawAsync("UPDATE Stocks SET Quantity = -1"));
        Assert.Equal(547, failure.Number);
        Assert.Equal(0m, await context.Stocks.Select(s => s.Quantity).SingleAsync());
        await context.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Stocks NOCHECK CONSTRAINT CK_Stocks_Quantity_Nonnegative");
        await context.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Stocks CHECK CONSTRAINT CK_Stocks_Quantity_Nonnegative");
        var untrusted = await Assert.ThrowsAsync<SqlException>(() => RunRolloutCheckAsync(context, "post"));
        Assert.Contains("untrusted", untrusted.Message);
    }

    [Fact]
    public async Task Upgrade_WithLegacyNegativeStock_FailsAndPreservesBalance()
    {
        await using var fixture = new SqlServerTestFixture();
        await fixture.InitializeToAsync(Previous);
        await using var context = fixture.CreateDbContext();
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO Stocks (CreateDate, UpdateDate, DeleteDate, Quantity)
            VALUES (SYSUTCDATETIME(), SYSUTCDATETIME(), SYSUTCDATETIME(), -1);
            """);
        var preflight = await Assert.ThrowsAsync<SqlException>(() => RunRolloutCheckAsync(context, "pre"));
        Assert.Contains("Negative stock", preflight.Message);
        var failure = await Assert.ThrowsAsync<SqlException>(() => context.Database.MigrateAsync());
        Assert.Equal(547, failure.Number);
        Assert.Equal(-1m, await context.Stocks.IgnoreQueryFilters().Select(s => s.Quantity).SingleAsync());
        Assert.Equal(Previous, (await context.Database.GetAppliedMigrationsAsync()).Last());
    }

    private static Task<int> RunRolloutCheckAsync(InventoryMVC.Data.ApplicationDbContext context, string phase)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "purchase-integrity-check.sql");
        var database = context.Database.GetDbConnection().Database;
        var sql = File.ReadAllText(path)
            .Replace("$(Phase)", phase, StringComparison.Ordinal)
            .Replace("$(ExpectedDatabase)", database, StringComparison.Ordinal);
        return context.Database.ExecuteSqlRawAsync(sql);
    }
}
