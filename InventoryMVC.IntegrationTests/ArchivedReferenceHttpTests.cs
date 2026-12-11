using InventoryMVC.Constants;
using InventoryMVC.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class ArchivedReferenceHttpTests(SqlServerTestFixture fixture)
    : IClassFixture<SqlServerTestFixture>
{
    [Fact]
    public async Task ArchivedProductRemainsVisibleInSalesPurchasesAndStockButNotNewTransactionSelectors()
    {
        await using var host = await InventoryHttpFactory.CreateAsync(fixture);
        await using var db = fixture.CreateDbContext();
        var category = new Category { CategoryName = "Archived reference category" };
        var product = new Product
        {
            Category = category, ProductName = "Archived reference product", Sku = "ARCHIVE-REFERENCE-PRODUCT",
            DeleteDate = DateTime.UtcNow
        };
        db.Sales.Add(new Sale { Product = product, SellingDate = DateTime.UtcNow, Description = "archived-product-sale", Quantity = 2, Price = 3 });
        db.Purchases.Add(new Purchase { Product = product, PurchaseDate = DateTime.UtcNow, Description = "archived-product-purchase", Quantity = 5, UnitPrice = 2 });
        db.Stocks.Add(new Stock { Product = product, Quantity = 3 });
        await db.SaveChangesAsync();

        using var admin = host.CreateActorClient(Roles.Admin);
        foreach (var register in new[] { "Sale", "Purchase", "Stock" })
        {
            var html = await admin.GetStringAsync($"/{register}/Index?limit=100");
            Assert.Contains("Archived reference product", html);
            Assert.Contains("Archived", html);
        }
        var dashboard = await admin.GetStringAsync("/Dashboard/Index");
        Assert.Contains("Archived reference product", dashboard);
        Assert.Contains("Archived", dashboard);

        Assert.DoesNotContain("Archived reference product", await admin.GetStringAsync("/Sale/AddSale"));
        Assert.DoesNotContain("Archived reference product", await admin.GetStringAsync("/Purchase/AddPurchase"));
        Assert.Equal(3, await db.Stocks.IgnoreQueryFilters().Where(s => s.ProductId == product.Id).Select(s => s.Quantity).SingleAsync());
    }

    [Fact]
    public async Task ArchivedSupplierNameRemainsVisibleInPurchaseHistory()
    {
        await using var host = await InventoryHttpFactory.CreateAsync(fixture);
        await using var db = fixture.CreateDbContext();
        var supplier = new Supplier { SupplierName = "Archived reference supplier", DeleteDate = DateTime.UtcNow };
        var product = new Product
        {
            Category = new Category { CategoryName = "Supplier reference category" },
            ProductName = "Supplier reference product", Sku = "ARCHIVE-REFERENCE-SUPPLIER"
        };
        db.Purchases.Add(new Purchase { Product = product, Supplier = supplier, PurchaseDate = DateTime.UtcNow, Quantity = 1, UnitPrice = 1 });
        await db.SaveChangesAsync();

        using var admin = host.CreateActorClient(Roles.Admin);
        var history = await admin.GetStringAsync("/Purchase/Index?limit=100");
        Assert.Contains("Archived reference supplier", history);
        Assert.Contains("Archived", history);
        Assert.DoesNotContain("Archived reference supplier", await admin.GetStringAsync("/Purchase/AddPurchase"));
    }

    [Fact]
    public async Task ActiveProductRemainsVisibleWhenItsCategoryIsArchived()
    {
        await using var host = await InventoryHttpFactory.CreateAsync(fixture);
        await using var db = fixture.CreateDbContext();
        var product = new Product
        {
            Category = new Category { CategoryName = "Archived product category", DeleteDate = DateTime.UtcNow },
            ProductName = "Product with archived category", Sku = "ARCHIVE-REFERENCE-CATEGORY"
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        using var admin = host.CreateActorClient(Roles.Admin);
        var products = await admin.GetStringAsync("/Product/Index?limit=100");
        Assert.Contains("Product with archived category", products);
        Assert.Contains("Archived product category", products);
        Assert.Contains("Archived", products);
        Assert.DoesNotContain("Archived product category", await admin.GetStringAsync("/Product/AddProduct"));
    }
}
