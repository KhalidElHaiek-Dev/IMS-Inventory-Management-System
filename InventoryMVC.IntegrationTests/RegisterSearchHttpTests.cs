using InventoryMVC.Constants;
using InventoryMVC.Models;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class RegisterSearchHttpTests(SqlServerTestFixture fixture)
    : IClassFixture<SqlServerTestFixture>
{
    [Theory]
    [InlineData("Purchase")]
    [InlineData("Sale")]
    public async Task SearchMatchesProductSubstringWithDateFilters(string register)
    {
        await using var host = await InventoryHttpFactory.CreateAsync(fixture);
        await using var db = fixture.CreateDbContext();
        var category = new Category { CategoryName = "Search test" };
        var match = new Product { Category = category, ProductName = "Daily CeraVe Lotion", Sku = "CV-001" };
        var other = new Product { Category = category, ProductName = "Other Lotion", Sku = "OT-001" };
        var date = new DateTime(2026, 12, 9);
        foreach (var (product, day, description) in new[]
        {
            (match, date, "included-row"),
            (match, date.AddDays(-2), "outside-date-row"),
            (other, date, "different-product-row")
        })
        {
            db.Sales.Add(new Sale { Product = product, SellingDate = day, Description = description, Quantity = 1, Price = 1 });
            db.Purchases.Add(new Purchase { Product = product, PurchaseDate = day, Description = description,
                Quantity = 1, UnitPrice = 1, PurchaseOrderNumber = description == "included-row" ? "PO-MATCH-123" : null });
        }
        await db.SaveChangesAsync();

        using var admin = host.CreateActorClient(Roles.Admin);
        var path = $"/{register}/Index?startDate=2026-12-08&endDate=2026-12-10&limit=25";
        var matching = await admin.GetStringAsync(path + "&sTerm=%20%20eRaV%20");
        Assert.Contains("included-row", matching);
        Assert.DoesNotContain("outside-date-row", matching);
        Assert.DoesNotContain("different-product-row", matching);
        Assert.Contains("name=\"limit\" value=\"25\"", matching);

        var empty = await admin.GetStringAsync(path + "&sTerm=unmatched-search");
        Assert.Contains("No matching records", empty);
        Assert.DoesNotContain("included-row", empty);

        if (register == "Purchase")
            Assert.Contains("included-row", await admin.GetStringAsync(path + "&sTerm=match-123"));
    }
}
