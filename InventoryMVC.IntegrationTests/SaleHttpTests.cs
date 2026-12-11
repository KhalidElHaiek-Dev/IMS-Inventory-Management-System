using System.Net;
using System.Text.RegularExpressions;
using InventoryMVC.Constants;
using InventoryMVC.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class SaleHttpTests(SqlServerTestFixture fixture) : IClassFixture<SqlServerTestFixture>, IAsyncLifetime
{
    private InventoryHttpFactory _factory = null!;

    public async Task InitializeAsync()
    {
        // xUnit constructs a class instance per case but shares its fixture database.
        _factory = await InventoryHttpFactory.CreateAsync(fixture);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Theory]
    [InlineData("AddSale")]
    [InlineData("UpdateSale")]
    [InlineData("DeleteSale")]
    public async Task SaleMutation_RequiresAdminPostAndValidAntiforgery(string action)
    {
        var (productId, saleId) = await SeedAsync();
        var baseline = await StateAsync(productId);
        var path = $"/Sale/{action}?id={saleId}";
        using var admin = _factory.CreateActorClient(Roles.Admin);
        using var anonymous = _factory.CreateActorClient();
        using var manager = _factory.CreateActorClient(Roles.Manager);

        var formPath = action == "DeleteSale" ? "/Sale/Index?limit=100" : path;
        using var getForm = await admin.GetAsync(formPath);
        Assert.Equal(HttpStatusCode.OK, getForm.StatusCode);
        var html = await getForm.Content.ReadAsStringAsync();
        var token = Hidden(html, "__RequestVerificationToken");
        var form = new Dictionary<string, string>
        {
            ["Id"] = saleId.ToString(),
            ["ProductId"] = productId.ToString(),
            ["Quantity"] = "3",
            ["Price"] = "10",
            ["SellingDate"] = "2026-12-09",
            ["Description"] = "HTTP mutation"
        };
        if (action == "UpdateSale")
            form["RowVersion"] = Hidden(html, "RowVersion");
        if (action == "DeleteSale")
            Assert.Matches($"""<form[^>]+action="/Sale/DeleteSale(?:/{saleId}|\?id={saleId})"[^>]*>""", html);

        using var get = await admin.GetAsync(path + $"&ProductId={productId}&Quantity=3");
        if (action == "DeleteSale")
            Assert.Contains(get.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        else
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(baseline, await StateAsync(productId));

        async Task AssertRejectedAsync(HttpClient client, HttpStatusCode expected, string? formToken)
        {
            using var content = PostContent(form, formToken);
            using var response = await client.PostAsync(path, content);
            Assert.Equal(expected, response.StatusCode);
            Assert.Equal(baseline, await StateAsync(productId));
        }

        await AssertRejectedAsync(anonymous, HttpStatusCode.Unauthorized, token);
        await AssertRejectedAsync(manager, HttpStatusCode.Forbidden, token);
        await AssertRejectedAsync(admin, HttpStatusCode.BadRequest, null);
        await AssertRejectedAsync(admin, HttpStatusCode.BadRequest, "invalid-token");
        using var anotherAdminSession = _factory.CreateActorClient(Roles.Admin);
        await AssertRejectedAsync(anotherAdminSession, HttpStatusCode.BadRequest, token);

        // Add binds an ID for legacy callers, but a normal create form has no ID.
        if (action == "AddSale")
            form.Remove("Id");
        using var valid = PostContent(form, token);
        using var accepted = await admin.PostAsync(action == "AddSale" ? "/Sale/AddSale" : path, valid);
        Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
        var after = await StateAsync(productId);
        switch (action)
        {
            case "AddSale":
                Assert.Equal(2m, after.Stock);
                Assert.Equal(2, after.Sales.Length);
                Assert.Contains(after.Sales, s => s.Quantity == 3m && !s.Deleted);
                break;
            case "UpdateSale":
                Assert.Equal(4m, after.Stock);
                Assert.Equal(3m, Assert.Single(after.Sales).Quantity);
                break;
            default:
                Assert.Equal(7m, after.Stock);
                Assert.True(Assert.Single(after.Sales).Deleted);
                break;
        }
    }

    private static FormUrlEncodedContent PostContent(Dictionary<string, string> fields, string? token) =>
        new(token is null ? fields : fields.Append(new("__RequestVerificationToken", token)));

    private static string Hidden(string html, string name)
    {
        var match = Regex.Match(html, $"""<input(?=[^>]*\bname="{Regex.Escape(name)}")[^>]*\bvalue="([^"]*)"[^>]*>""");
        Assert.True(match.Success, $"Expected hidden field {name}.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private async Task<(int ProductId, int SaleId)> SeedAsync()
    {
        await using var context = fixture.CreateDbContext();
        var product = new Product
        {
            ProductName = "HTTP product", Sku = "HTTP-TEST", Price = 10m,
            Category = new Category { CategoryName = "HTTP category" }
        };
        var sale = new Sale { Product = product, Quantity = 2m, Price = 10m, Description = "Before HTTP" };
        context.Sales.Add(sale);
        context.Stocks.Add(new Stock { Product = product, Quantity = 5m });
        await context.SaveChangesAsync();
        return (product.Id, sale.Id);
    }

    private async Task<SaleState> StateAsync(int productId)
    {
        await using var context = fixture.CreateDbContext();
        var stock = await context.Stocks.SingleAsync(s => s.ProductId == productId);
        var sales = await context.Sales.IgnoreQueryFilters().Where(s => s.ProductId == productId)
            .OrderBy(s => s.Id).ToListAsync();
        return new SaleState(stock.Quantity, stock.UpdateDate, sales.Select(s =>
            new SaleRow(s.Id, s.Quantity, s.DeleteDate.HasValue, Convert.ToBase64String(s.RowVersion))).ToArray());
    }

    private sealed record SaleRow(int Id, decimal Quantity, bool Deleted, string Version);
    private sealed record SaleState(decimal Stock, DateTime StockUpdated, SaleRow[] Sales)
    {
        public bool Equals(SaleState? other) => other is not null && Stock == other.Stock
            && StockUpdated == other.StockUpdated && Sales.SequenceEqual(other.Sales);
        public override int GetHashCode() => HashCode.Combine(Stock, StockUpdated);
    }
}
