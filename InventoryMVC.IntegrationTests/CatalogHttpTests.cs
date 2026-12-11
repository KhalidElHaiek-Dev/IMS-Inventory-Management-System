using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using InventoryMVC.Constants;
using InventoryMVC.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class CatalogHttpTests(SqlServerTestFixture fixture)
    : IClassFixture<SqlServerTestFixture>, IAsyncLifetime
{
    private InventoryHttpFactory _host = null!;

    public async Task InitializeAsync() => _host = await InventoryHttpFactory.CreateAsync(fixture);
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("Product", "Add")]
    [InlineData("Product", "Update")]
    [InlineData("Product", "Delete")]
    [InlineData("Category", "Add")]
    [InlineData("Category", "Update")]
    [InlineData("Category", "Delete")]
    [InlineData("Supplier", "Add")]
    [InlineData("Supplier", "Update")]
    [InlineData("Supplier", "Delete")]
    public async Task CatalogWrites_RequireAdminAndAntiforgery(string entity, string verb)
    {
        var (categoryId, productId, supplierId) = await SeedAsync();
        var id = entity switch { "Category" => categoryId, "Product" => productId, _ => supplierId };
        var action = verb + entity;
        var path = $"/{entity}/{action}" + (verb == "Add" ? "" : $"?id={id}");
        using var admin = _host.CreateActorClient(Roles.Admin);
        using var anonymous = _host.CreateActorClient();
        using var manager = _host.CreateActorClient(Roles.Manager);

        var before = await SnapshotAsync();
        using var formResponse = await admin.GetAsync(verb == "Delete" ? $"/{entity}/Index?limit=100" : path);
        Assert.Equal(HttpStatusCode.OK, formResponse.StatusCode);
        var html = await formResponse.Content.ReadAsStringAsync();
        if (verb == "Delete")
            Assert.Matches($"""<form[^>]+action="/{entity}/{action}(?:/{id}|\?id={id})"[^>]*>""", html);
        var tokenMatch = Regex.Match(html, """name="__RequestVerificationToken"[^>]+value="([^"]+)"[^>]*>""");
        Assert.True(tokenMatch.Success, "The Razor form did not emit an antiforgery token.");
        var token = WebUtility.HtmlDecode(tokenMatch.Groups[1].Value);
        var name = $"Changed-{Guid.NewGuid():N}";
        var fields = new Dictionary<string, string>
        {
            [entity + "Name"] = name, ["Sku"] = name, ["Price"] = "10",
            ["CreateDate"] = "2026-12-09", ["CategoryId"] = categoryId.ToString()
        };
        if (entity == "Category")
            fields.Remove("CategoryId");
        if (verb != "Add")
            fields["Id"] = id.ToString();

        using var get = await admin.GetAsync(path + (path.Contains('?') ? "&" : "?") + $"{entity}Name={name}");
        if (verb == "Delete")
            Assert.Contains(get.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        else
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(before, await SnapshotAsync());

        async Task<HttpStatusCode> PostAsync(HttpClient client, string? requestToken)
        {
            using var body = new FormUrlEncodedContent(requestToken is null
                ? fields : fields.Append(new("__RequestVerificationToken", requestToken)));
            using var response = await client.PostAsync(path, body);
            return response.StatusCode;
        }

        foreach (var (client, requestToken, status) in new[]
        {
            (anonymous, token, HttpStatusCode.Unauthorized),
            (manager, token, HttpStatusCode.Forbidden),
            (admin, (string?)null, HttpStatusCode.BadRequest),
            (admin, "invalid", HttpStatusCode.BadRequest)
        })
        {
            Assert.Equal(status, await PostAsync(client, requestToken));
            Assert.Equal(before, await SnapshotAsync());
        }

        Assert.Equal(HttpStatusCode.Redirect, await PostAsync(admin, token));
        await using var context = fixture.CreateDbContext();
        var rows = await (entity switch
        {
            "Product" => context.Products.IgnoreQueryFilters().Select(x => new CatalogRow(x.Id, x.ProductName, x.DeleteDate)),
            "Category" => context.Categories.IgnoreQueryFilters().Select(x => new CatalogRow(x.Id, x.CategoryName, x.DeleteDate)),
            _ => context.Suppliers.IgnoreQueryFilters().Select(x => new CatalogRow(x.Id, x.SupplierName, x.DeleteDate))
        }).ToListAsync();
        if (verb == "Delete")
        {
            Assert.NotNull(Assert.Single(rows, x => x.Id == id).Deleted);
            var deletedState = await SnapshotAsync();
            fields["__RequestVerificationToken"] = token;
            using var editBody = new FormUrlEncodedContent(fields);
            using var editResponse = await admin.PostAsync($"/{entity}/Update{entity}?id={id}", editBody);
            Assert.Equal(HttpStatusCode.NotFound, editResponse.StatusCode);
            Assert.Equal(deletedState, await SnapshotAsync());
        }
        else
        {
            var saved = Assert.Single(rows, x => x.Name == name);
            Assert.Null(saved.Deleted);
            if (verb == "Update")
                Assert.Equal(id, saved.Id);
            else
                Assert.NotEqual(id, saved.Id);
        }
    }

    [Fact]
    public async Task StockList_RequiresAdmin()
    {
        using var anonymous = _host.CreateActorClient();
        using var manager = _host.CreateActorClient(Roles.Manager);
        using var admin = _host.CreateActorClient(Roles.Admin);
        using var challenge = await anonymous.GetAsync("/Stock/Index");
        using var denied = await manager.GetAsync("/Stock/Index");
        using var allowed = await admin.GetAsync("/Stock/Index");
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    private async Task<(int CategoryId, int ProductId, int SupplierId)> SeedAsync()
    {
        await using var context = fixture.CreateDbContext();
        var category = new Category { CategoryName = "Catalog test category" };
        var supplier = new Supplier { SupplierName = "Catalog test supplier" };
        var product = new Product { ProductName = "Catalog test product", Sku = "CATALOG", Category = category, Supplier = supplier };
        context.Products.Add(product);
        context.Stocks.Add(new Stock { Product = product, Quantity = 5m });
        await context.SaveChangesAsync();
        return (category.Id, product.Id, supplier.Id);
    }

    private async Task<string> SnapshotAsync()
    {
        await using var context = fixture.CreateDbContext();
        return JsonSerializer.Serialize(new
        {
            Categories = await context.Categories.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            Products = await context.Products.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            Suppliers = await context.Suppliers.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            Stock = await context.Stocks.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.Id).ToListAsync()
        });
    }

    private sealed record CatalogRow(int Id, string Name, DateTime? Deleted);
}
