using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class SaleMigrationTests
{
    [Fact]
    public async Task Upgrade_ExistingSalesReceiveDistinctVersionsAndKeepTheirData()
    {
        const string initial = "20261204161128_InitialCreate";
        await using var fixture = new SqlServerTestFixture();
        await fixture.InitializeToAsync(initial);
        await using var context = fixture.CreateDbContext();
        await context.Database.ExecuteSqlRawAsync("""
            DECLARE @now datetime2 = SYSUTCDATETIME();
            INSERT INTO Categories (CreateDate, UpdateDate, CategoryName)
            VALUES (@now, @now, N'Legacy category');
            INSERT INTO Products (CreateDate, UpdateDate, ProductName, CategoryId, Price, Sku)
            VALUES (@now, @now, N'Legacy product', SCOPE_IDENTITY(), 10, N'LEGACY');
            DECLARE @productId int = SCOPE_IDENTITY();
            INSERT INTO Sales (CreateDate, UpdateDate, ProductId, SellingDate, Quantity, Description, Price, DeleteDate)
            VALUES (@now, @now, @productId, @now, 2, N'Legacy active', 10, NULL),
                   (@now, @now, @productId, @now, 3, N'Legacy deleted', 10, @now);
            """);

        var migrator = context.GetService<IMigrator>();
        var script = migrator.GenerateScript(initial, "20261208180051_AddSaleRowVersion");
        Assert.Contains("ALTER TABLE [Sales] ADD [RowVersion] rowversion NOT NULL;", script);
        Assert.DoesNotContain("DEFAULT", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP ", script, StringComparison.OrdinalIgnoreCase);
        Assert.False(context.Database.HasPendingModelChanges());
        await migrator.MigrateAsync();

        var sales = await context.Sales.IgnoreQueryFilters().OrderBy(s => s.Id).ToListAsync();
        Assert.Equal(2, sales.Count);
        Assert.Equal((2m, "Legacy active", 10m), (sales[0].Quantity, sales[0].Description, sales[0].Price));
        Assert.Equal((3m, "Legacy deleted", 10m), (sales[1].Quantity, sales[1].Description, sales[1].Price));
        Assert.Null(sales[0].DeleteDate);
        Assert.NotNull(sales[1].DeleteDate);
        Assert.All(sales, sale => Assert.Equal(8, sale.RowVersion.Length));
        Assert.False(sales[0].RowVersion.SequenceEqual(sales[1].RowVersion));
        var oldVersion = sales[0].RowVersion.ToArray();
        sales[0].Description = "Updated after upgrade";
        await context.SaveChangesAsync();
        Assert.False(oldVersion.SequenceEqual(sales[0].RowVersion));
    }
}
