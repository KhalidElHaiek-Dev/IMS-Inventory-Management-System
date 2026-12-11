using System;
using System.Threading.Tasks;
using InventoryMVC.Controllers;
using InventoryMVC.Models;
using InventoryMVC.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Microsoft.EntityFrameworkCore;
using System.Linq;

namespace InventoryMVC.IntegrationTests;

public class SaleControllerTests : IClassFixture<SqlServerTestFixture>
{
    private readonly SqlServerTestFixture _fixture;

    public SaleControllerTests(SqlServerTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AddSale_ConcurrentRequests_OnlyOneSucceeds()
    {
        // Arrange

        var productId = await SeedProductAsync();

        // Act

        var startGate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        async Task<IActionResult> AttemptSaleAsync()
        {
            await startGate.Task;
            return await SubmitSaleAsync(productId, 4m);
        }

        var task1 = AttemptSaleAsync();
        var task2 = AttemptSaleAsync();

        startGate.SetResult(true);

        var results = await Task.WhenAll(task1, task2);

        // Assert
        var success = Assert.Single(results.OfType<RedirectToActionResult>());

        Assert.Equal("AddSale", success.ActionName);

        Assert.Single(results.OfType<ViewResult>());
        await using var verificationContext = _fixture.CreateDbContext();

        var sales = await verificationContext.Sales
            .Where(s => s.ProductId == productId)
            .ToListAsync();

        Assert.Single(sales);

        var finalStock = await verificationContext.Stocks
            .SingleAsync(s => s.ProductId == productId);

        Assert.Equal(1m, finalStock.Quantity);
    }

    [Fact]
    public async Task AddSale_InsertFails_StockIsRolledBack()
    {
        var productId = await SeedProductAsync();

        // Direct controller invocation bypasses MVC validation, so SQL Server
        // rejects the oversized description after the stock update.
        var result = await SubmitSaleAsync(productId, 4m, new string('x', 301));

        Assert.IsType<ViewResult>(result);
        await using var context = _fixture.CreateDbContext();
        Assert.False(await context.Sales.AnyAsync(s => s.ProductId == productId));
        var stock = await context.Stocks.SingleAsync(s => s.ProductId == productId);
        Assert.Equal(5m, stock.Quantity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task AddSale_NonpositiveQuantity_LeavesInventoryUnchanged(int quantity)
    {
        var productId = await SeedProductAsync();

        var result = await SubmitSaleAsync(productId, quantity);

        Assert.IsType<ViewResult>(result);
        await using var context = _fixture.CreateDbContext();
        Assert.False(await context.Sales.AnyAsync(s => s.ProductId == productId));
        var stock = await context.Stocks.SingleAsync(s => s.ProductId == productId);
        Assert.Equal(5m, stock.Quantity);
    }

    [Fact]
    public async Task AddSale_ExactAvailableQuantity_LeavesZeroStock()
    {
        var productId = await SeedProductAsync();

        var result = await SubmitSaleAsync(productId, 5m);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(SaleController.AddSale), redirect.ActionName);
        await using var context = _fixture.CreateDbContext();
        var sale = await context.Sales.SingleAsync(s => s.ProductId == productId);
        Assert.Equal(5m, sale.Quantity);
        var stock = await context.Stocks.SingleAsync(s => s.ProductId == productId);
        Assert.Equal(0m, stock.Quantity);
    }

    [Fact]
    public async Task UpdateSale_MissingSale_ReturnsNotFound()
    {
        var productId = await SeedProductAsync();
        await using var context = _fixture.CreateDbContext();
        using var controller = CreateController(context);

        var result = await controller.UpdateSale(new EditSaleViewModel { ProductId = productId, Quantity = 4m, RowVersion = Convert.ToBase64String(new byte[8]) });

        Assert.IsType<NotFoundResult>(result);
        await using var verification = _fixture.CreateDbContext();
        Assert.False(await verification.Sales.AnyAsync(s => s.ProductId == productId));
        Assert.Equal(5m, (await verification.Stocks.SingleAsync(s => s.ProductId == productId)).Quantity);
    }

    [Fact]
    public async Task UpdateSale_ProductChange_RejectsWithoutChangingEitherStock()
    {
        var original = await SeedSaleAsync();
        var otherProductId = await SeedProductAsync();
        await using var context = _fixture.CreateDbContext();
        using var controller = CreateController(context);

        var result = await controller.UpdateSale(CreateSaleEdit(original, otherProductId, 4m));

        Assert.IsType<ViewResult>(result);
        Assert.Single(controller.ModelState[nameof(AddSaleViewModel.ProductId)]!.Errors);
        await using var verification = _fixture.CreateDbContext();
        var saved = await verification.Sales.SingleAsync(s => s.Id == original.Id);
        Assert.Equal(original.ProductId, saved.ProductId);
        Assert.Equal(original.Quantity, saved.Quantity);
        Assert.Equal(original.UpdateDate, saved.UpdateDate);
        Assert.Equal(5m, (await verification.Stocks.SingleAsync(s => s.ProductId == original.ProductId)).Quantity);
        Assert.Equal(5m, (await verification.Stocks.SingleAsync(s => s.ProductId == otherProductId)).Quantity);
    }

    [Theory]
    [InlineData(4, 3)]
    [InlineData(1, 6)]
    public async Task UpdateSale_ChangesPermittedFieldsAndAppliesQuantityDelta(int quantity, int expectedStock)
    {
        var original = await SeedSaleAsync();
        var edit = CreateSaleEdit(original, original.ProductId, quantity);
        await using var context = _fixture.CreateDbContext();
        using var controller = CreateController(context);

        var before = DateTime.UtcNow;
        var result = await controller.UpdateSale(edit);
        var after = DateTime.UtcNow;

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(SaleController.Index), redirect.ActionName);
        await using var verification = _fixture.CreateDbContext();
        var saved = await verification.Sales.SingleAsync(s => s.ProductId == original.ProductId);
        Assert.Equal(original.Id, saved.Id);
        Assert.Equal(original.ProductId, saved.ProductId);
        Assert.Equal(original.CreateDate, saved.CreateDate);
        Assert.InRange(saved.UpdateDate, before, after);
        Assert.Equal(edit.Quantity, saved.Quantity);
        Assert.Equal(edit.Price, saved.Price);
        Assert.Equal(edit.SellingDate, saved.SellingDate);
        Assert.Equal(edit.Description, saved.Description);
        Assert.Equal((decimal)expectedStock, (await verification.Stocks.SingleAsync(s => s.ProductId == original.ProductId)).Quantity);
    }

    [Fact]
    public async Task UpdateSale_ConcurrentIncreases_DoNotOversellStock()
    {
        var productId = await SeedProductAsync();
        var sales = await SeedSalesAsync(productId, 1m, 1m);
        var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<IActionResult> AttemptUpdateAsync(Sale sale)
        {
            await startGate.Task;
            await using var context = _fixture.CreateDbContext();
            using var controller = CreateController(context);
            return await controller.UpdateSale(CreateSaleEdit(sale, productId, 4m));
        }

        var attempts = sales.Select(AttemptUpdateAsync).ToArray();
        startGate.SetResult(true);
        var results = await Task.WhenAll(attempts);

        Assert.Single(results.OfType<RedirectToActionResult>());
        Assert.Single(results.OfType<ViewResult>());

        await using var verification = _fixture.CreateDbContext();
        var saleIds = sales.Select(seed => seed.Id).ToArray();
        var savedQuantities = await verification.Sales
            .Where(s => saleIds.Contains(s.Id))
            .Select(s => s.Quantity)
            .OrderBy(quantity => quantity)
            .ToListAsync();
        Assert.Equal([1m, 4m], savedQuantities);
        Assert.Equal(2m, (await verification.Stocks.SingleAsync(s => s.ProductId == productId)).Quantity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-base64")]
    [InlineData("AQID")]
    public async Task UpdateSale_InvalidVersion_PreservesStock(string? version)
    {
        var original = await SeedSaleAsync();
        var edit = CreateSaleEdit(original, original.ProductId, 4m);
        edit.RowVersion = version;
        await using var context = _fixture.CreateDbContext();
        using var controller = CreateController(context);
        Assert.IsType<ViewResult>(await controller.UpdateSale(edit));
        Assert.Single(controller.ModelState[nameof(EditSaleViewModel.RowVersion)]!.Errors);
        await AssertSaleStateAsync(original, 2m, 5m, deleted: false);
    }

    [Fact]
    public async Task UpdateSale_StaleForm_RejectsBeforeStockAdjustment()
    {
        var original = await SeedSaleAsync();
        await using var first = _fixture.CreateDbContext();
        using var winner = CreateController(first);
        var form = Assert.IsType<EditSaleViewModel>(
            Assert.IsType<ViewResult>(await winner.UpdateSale(original.Id)).Model);
        var accepted = CreateSaleEdit(original, original.ProductId, 3m);
        Assert.Equal(accepted.RowVersion, form.RowVersion);
        Assert.IsType<RedirectToActionResult>(await winner.UpdateSale(accepted));
        await using var second = _fixture.CreateDbContext(new RejectStockWrite());
        using var stale = CreateController(second);
        form.Quantity = 4m;
        Assert.Equal(409, Assert.IsType<ViewResult>(await stale.UpdateSale(form)).StatusCode);
        await AssertSaleStateAsync(original, 3m, 4m, deleted: false);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SameSale_ConcurrentMutations_ApplyStockExactlyOnce(bool firstDeletes, bool secondDeletes)
    {
        var original = await SeedSaleAsync();
        var gate = new StockWriteGate();
        async Task<(IActionResult Result, object? Error)> MutateAsync(bool delete)
        {
            await using var context = _fixture.CreateDbContext(gate);
            using var controller = CreateController(context);
            var result = delete ? await controller.DeleteSale(original.Id)
                : await controller.UpdateSale(CreateSaleEdit(original, original.ProductId, 4m));
            return (result, controller.TempData["Error"]);
        }

        var results = await Task.WhenAll(MutateAsync(firstDeletes), MutateAsync(secondDeletes));
        var conflicts = results.Where(r => r.Result is ViewResult { StatusCode: 409 }
            || Equals(r.Error, "The sale changed before it could be archived. Review the latest record before trying again.")).ToArray();
        Assert.Single(conflicts);
        var winner = results[0].Equals(conflicts[0]) ? 1 : 0;
        var deleted = winner == 0 ? firstDeletes : secondDeletes;
        await AssertSaleStateAsync(original, deleted ? 2m : 4m, deleted ? 7m : 3m, deleted);
    }

    private async Task AssertSaleStateAsync(Sale original, decimal quantity, decimal stock, bool deleted)
    {
        await using var context = _fixture.CreateDbContext();
        var sale = await context.Sales.IgnoreQueryFilters().SingleAsync(s => s.Id == original.Id);
        Assert.Equal(quantity, sale.Quantity);
        Assert.Equal(deleted, sale.DeleteDate.HasValue);
        Assert.Equal(stock, (await context.Stocks.SingleAsync(s => s.ProductId == original.ProductId)).Quantity);
    }

    private sealed class RejectStockWrite : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The stale form reached a database write.");
    }

    private async Task<Sale> SeedSaleAsync()
    {
        var productId = await SeedProductAsync();
        await using var context = _fixture.CreateDbContext();
        var sale = new Sale
        {
            ProductId = productId,
            Quantity = 2m,
            Price = 10m,
            Description = "Original sale",
            CreateDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            UpdateDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        context.Sales.Add(sale);
        await context.SaveChangesAsync();
        return sale;
    }

    private async Task<IReadOnlyList<Sale>> SeedSalesAsync(int productId, params decimal[] quantities)
    {
        await using var context = _fixture.CreateDbContext();
        var sales = quantities.Select(quantity => new Sale
        {
            ProductId = productId,
            Quantity = quantity,
            Price = 10m,
            Description = "Concurrent update seed",
            CreateDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            UpdateDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        }).ToList();
        context.Sales.AddRange(sales);
        await context.SaveChangesAsync();
        return sales;
    }

    private static EditSaleViewModel CreateSaleEdit(Sale sale, int productId, decimal quantity) => new()
    {
        Id = sale.Id,
        RowVersion = Convert.ToBase64String(sale.RowVersion),
        ProductId = productId,
        Quantity = quantity,
        CreateDate = new DateTime(2000, 1, 1),
        SellingDate = new DateTime(2025, 2, 1),
        Price = 12m,
        Description = "Edited sale"
    };

    private async Task<int> SeedProductAsync()
    {
        await using var context = _fixture.CreateDbContext();
        var product = new Product
        {
            ProductName = "Test product",
            Sku = "TEST-001",
            Price = 10m,
            Category = new Category { CategoryName = "Test category" }
        };
        context.Stocks.Add(new Stock { Quantity = 5m, Product = product });
        await context.SaveChangesAsync();
        return product.Id;
    }

    private async Task<IActionResult> SubmitSaleAsync(int productId, decimal quantity, string description = "Test sale")
    {
        await using var context = _fixture.CreateDbContext();
        using var controller = CreateController(context);
        return await controller.AddSale(new AddSaleViewModel
        {
            ProductId = productId,
            Quantity = quantity,
            Price = 10m,
            SellingDate = DateTime.UtcNow,
            Description = description
        });
    }

    private static SaleController CreateController(InventoryMVC.Data.ApplicationDbContext context) =>
        new(context, NullLogger<SaleController>.Instance)
        {
            TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
        };
}
