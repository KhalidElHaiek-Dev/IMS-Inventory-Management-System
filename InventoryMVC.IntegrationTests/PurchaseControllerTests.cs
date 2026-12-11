using InventoryMVC.Controllers;
using System.Data.Common;
using System.Security.Claims;
using InventoryMVC.Data;
using InventoryMVC.Mappers;
using InventoryMVC.Models;
using InventoryMVC.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class PurchaseControllerTests(SqlServerTestFixture fixture) : IClassFixture<SqlServerTestFixture>
{
    [Fact]
    public async Task PreDeploymentCreateForm_WithoutKeyCannotCreditStock()
    {
        var product = await SeedProductAsync(5m);
        var input = Input(product, 2);
        input.CreationKey = null;
        await using var context = fixture.CreateDbContext();
        using var controller = Controller(context);
        Assert.IsType<ViewResult>(await controller.AddPurchase(input));
        Assert.Single(controller.ModelState[nameof(input.CreationKey)]!.Errors);
        Assert.Equal(5m, await StockAsync(context, product));
        Assert.False(await context.Purchases.AnyAsync(p => p.ProductId == product));
    }

    [Fact]
    public async Task ConcurrentFirstPurchases_CreateOneStockRowAndCreditBoth()
    {
        var product = await SeedProductAsync(null);
        var gate = new StockWriteGate();
        async Task<IActionResult> AddAsync(int quantity)
        {
            await using var context = fixture.CreateDbContext(gate);
            using var controller = Controller(context);
            return await controller.AddPurchase(Input(product, quantity));
        }

        var results = await Task.WhenAll(AddAsync(2), AddAsync(3));
        Assert.All(results, result => Assert.IsType<RedirectToActionResult>(result));
        await using var verify = fixture.CreateDbContext();
        Assert.Equal(2, await verify.Purchases.CountAsync(p => p.ProductId == product));
        Assert.Equal(5m, await StockAsync(verify, product));
    }

    [Theory]
    [InlineData("add", 5)]
    [InlineData("edit", 5)]
    [InlineData("delete", 1)]
    public async Task PurchaseAndSale_ConcurrentWritesApplyBothAdjustments(string mutation, int expectedStock)
    {
        var product = await SeedProductAsync(5m);
        var original = await SeedPurchaseAsync(product);
        var gate = new StockWriteGate();
        await using var purchaseContext = fixture.CreateDbContext(gate);
        await using var saleContext = fixture.CreateDbContext(gate);
        using var purchase = Controller(purchaseContext);
        using var sale = new SaleController(saleContext, NullLogger<SaleController>.Instance) { TempData = TempData() };
        var edit = original.ToAddPurchaseViewModel();
        edit.Quantity = 4m;
        var purchaseTask = mutation switch
        {
            "add" => purchase.AddPurchase(Input(product, 2)),
            "edit" => purchase.UpdatePurchase(edit),
            _ => purchase.DeletePurchase(original.Id)
        };
        var results = await Task.WhenAll(purchaseTask, sale.AddSale(new AddSaleViewModel
        {
            ProductId = product, Quantity = 2m, Price = 10m, Description = "Concurrent sale"
        }));
        Assert.All(results, result => Assert.IsType<RedirectToActionResult>(result));
        Assert.Null(purchase.TempData["Error"]);
        await using var verify = fixture.CreateDbContext();
        Assert.Equal((decimal)expectedStock, await StockAsync(verify, product));
        Assert.Equal(2m, (await verify.Sales.SingleAsync(s => s.ProductId == product)).Quantity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SamePurchase_ConcurrentMutationsRollbackLosingStockWrite(bool firstDeletes, bool secondDeletes)
    {
        var product = await SeedProductAsync(5m);
        var original = await SeedPurchaseAsync(product);
        var gate = new StockWriteGate();
        async Task<bool> MutateAsync(bool delete)
        {
            await using var context = fixture.CreateDbContext(gate);
            using var controller = Controller(context);
            var edit = original.ToAddPurchaseViewModel();
            edit.Quantity = 4m;
            var result = delete ? await controller.DeletePurchase(original.Id) : await controller.UpdatePurchase(edit);
            var conflict = result is ViewResult { StatusCode: 409 }
                || Equals(controller.TempData["Error"], "The purchase changed before it could be archived. Review the latest record before trying again.");
            if (!conflict)
            {
                Assert.IsType<RedirectToActionResult>(result);
                Assert.Null(controller.TempData["Error"]);
            }
            return conflict;
        }

        var conflicts = await Task.WhenAll(MutateAsync(firstDeletes), MutateAsync(secondDeletes));
        Assert.Single(conflicts, conflict => conflict);
        var deleted = conflicts[0] ? secondDeletes : firstDeletes;
        await using var verify = fixture.CreateDbContext();
        var stored = await verify.Purchases.IgnoreQueryFilters().SingleAsync(p => p.Id == original.Id);
        Assert.Equal(deleted, stored.DeleteDate.HasValue);
        Assert.Equal(deleted ? 2m : 4m, stored.Quantity);
        Assert.Equal(deleted ? 3m : 7m, await StockAsync(verify, product));
    }

    [Fact]
    public async Task StaleAndMissingTokens_DoNotApplyAnotherDelta()
    {
        var product = await SeedProductAsync(5m);
        var original = await SeedPurchaseAsync(product);
        await using var first = fixture.CreateDbContext();
        using var writer = Controller(first);
        var form = Assert.IsType<AddPurchaseViewModel>(Assert.IsType<ViewResult>(await writer.UpdatePurchase(original.Id)).Model);
        form.Quantity = 1m;
        Assert.IsType<RedirectToActionResult>(await writer.UpdatePurchase(form));
        await using var second = fixture.CreateDbContext();
        using var stale = Controller(second);
        form.Quantity = 4m;
        Assert.Equal(409, Assert.IsType<ViewResult>(await stale.UpdatePurchase(form)).StatusCode);
        form.RowVersion = null;
        await using var third = fixture.CreateDbContext();
        using var missing = Controller(third);
        Assert.IsType<ViewResult>(await missing.UpdatePurchase(form));
        Assert.Single(missing.ModelState[nameof(form.RowVersion)]!.Errors);
        await using var verify = fixture.CreateDbContext();
        Assert.Equal(4m, await StockAsync(verify, product));
        var saved = await verify.Purchases.SingleAsync(p => p.Id == original.Id);
        Assert.Equal(1m, saved.Quantity);
        Assert.Equal(original.CreateDate, saved.CreateDate);
        Assert.True(saved.UpdateDate > original.UpdateDate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProductTransfer_ReversesOldCreditAndRollsBackIfDestinationStockIsMissing(bool destinationExists)
    {
        var source = await SeedProductAsync(5m);
        var destination = await SeedProductAsync(destinationExists ? 7m : null);
        var original = await SeedPurchaseAsync(source);
        await using var context = fixture.CreateDbContext();
        using var controller = Controller(context);
        var edit = original.ToAddPurchaseViewModel();
        edit.ProductId = destination;
        edit.Quantity = 3m;
        var result = await controller.UpdatePurchase(edit);
        await using var verify = fixture.CreateDbContext();
        var saved = await verify.Purchases.SingleAsync(p => p.Id == original.Id);
        if (destinationExists)
        {
            Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(destination, saved.ProductId);
            Assert.Equal(3m, saved.Quantity);
            Assert.Equal(3m, await StockAsync(verify, source));
            Assert.Equal(10m, await StockAsync(verify, destination));
        }
        else
        {
            Assert.IsType<ViewResult>(result);
            Assert.Equal(source, saved.ProductId);
            Assert.Equal(2m, saved.Quantity);
            Assert.Equal(5m, await StockAsync(verify, source));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PurchaseInsertFailure_RollsBackStock(bool hasStock)
    {
        var product = await SeedProductAsync(hasStock ? 5m : null);
        await using var context = fixture.CreateDbContext();
        using var controller = Controller(context);
        var input = Input(product, 2);
        input.SupplierId = -1; // Force a foreign-key failure after the stock write.
        Assert.IsType<ViewResult>(await controller.AddPurchase(input));
        await using var verify = fixture.CreateDbContext();
        Assert.False(await verify.Purchases.AnyAsync(p => p.ProductId == product));
        var stock = await verify.Stocks.SingleOrDefaultAsync(s => s.ProductId == product);
        Assert.Equal(hasStock ? 5m : (decimal?)null, stock?.Quantity);
        // A rejected request leaves no durable receipt, so corrected input can reuse the key.
        await using var retryContext = fixture.CreateDbContext();
        using var retry = Controller(retryContext);
        input.SupplierId = null;
        Assert.IsType<RedirectToActionResult>(await retry.AddPurchase(input));
        Assert.Equal(hasStock ? 7m : 2m, await StockAsync(verify, product));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentReplays_KeepOneCreditAndRejectConflictingPayload(bool changePayload)
    {
        var product = await SeedProductAsync(5m);
        var key = Guid.NewGuid();
        var gate = new StockWriteGate();
        var first = Input(product, 2);
        var second = Input(product, changePayload ? 3 : 2);
        first.CreationKey = second.CreationKey = key;
        second.PurchaseDate = first.PurchaseDate;
        async Task<IActionResult> SubmitAsync(AddPurchaseViewModel input)
        {
            await using var context = fixture.CreateDbContext(gate);
            using var controller = Controller(context);
            return await controller.AddPurchase(input);
        }

        var results = await Task.WhenAll(SubmitAsync(first), SubmitAsync(second));
        Assert.Equal(changePayload ? 1 : 2, results.OfType<RedirectToActionResult>().Count());
        Assert.Equal(changePayload ? 1 : 0, results.OfType<ViewResult>().Count(r => r.StatusCode == 409));
        await using var verify = fixture.CreateDbContext();
        var purchase = await verify.Purchases.SingleAsync(p => p.ProductId == product);
        Assert.Equal(5m + purchase.Quantity, await StockAsync(verify, product));
    }

    [Fact]
    public async Task Replay_IsScopedToCreatorAndSurvivesEditAndSoftDelete()
    {
        var product = await SeedProductAsync(5m);
        var input = Input(product, 2);
        async Task<IActionResult> SubmitAsync(string user)
        {
            await using var context = fixture.CreateDbContext();
            using var controller = Controller(context, user);
            return await controller.AddPurchase(input);
        }

        Assert.IsType<RedirectToActionResult>(await SubmitAsync("first"));
        Assert.IsType<RedirectToActionResult>(await SubmitAsync("second"));
        var originalKey = input.CreationKey;
        input.CreationKey = Guid.NewGuid();
        Assert.IsType<RedirectToActionResult>(await SubmitAsync("first"));
        input.CreationKey = originalKey;
        await using var writer = fixture.CreateDbContext();
        var original = await writer.Purchases.SingleAsync(p => p.CreationUserId == "first" && p.CreationKey == originalKey);
        var originalFingerprint = original.CreationFingerprint!.ToArray();
        using var editor = Controller(writer, "first");
        var edit = original.ToAddPurchaseViewModel();
        edit.CreationKey = Guid.NewGuid();
        edit.Description = "Edited";
        Assert.IsType<RedirectToActionResult>(await editor.UpdatePurchase(edit));
        Assert.IsType<RedirectToActionResult>(await editor.DeletePurchase(original.Id));
        Assert.Null(editor.TempData["Error"]);
        Assert.IsType<RedirectToActionResult>(await SubmitAsync("first"));
        await using var verify = fixture.CreateDbContext();
        var saved = await verify.Purchases.IgnoreQueryFilters().SingleAsync(p => p.Id == original.Id);
        Assert.NotNull(saved.DeleteDate);
        Assert.Equal(originalKey, saved.CreationKey);
        Assert.Equal(originalFingerprint, saved.CreationFingerprint);
        Assert.Equal(3, await verify.Purchases.IgnoreQueryFilters().CountAsync(p => p.ProductId == product));
        Assert.Equal(9m, await StockAsync(verify, product));
    }

    [Fact]
    public async Task LostCommitAcknowledgment_RecoversCommittedCreationWithoutDoubleCredit()
    {
        var product = await SeedProductAsync(5m);
        var input = Input(product, 2);
        await using var context = fixture.CreateDbContext(new LoseCommitAcknowledgment());
        using var controller = Controller(context);
        Assert.IsType<RedirectToActionResult>(await controller.AddPurchase(input));
        await using var retryContext = fixture.CreateDbContext();
        using var retry = Controller(retryContext);
        Assert.IsType<RedirectToActionResult>(await retry.AddPurchase(input));
        Assert.Equal(1, await retryContext.Purchases.CountAsync(p => p.ProductId == product));
        Assert.Equal(7m, await StockAsync(retryContext, product));
    }

    [Fact]
    public async Task RolledBackCreation_CanRetryExactPayloadAndKey()
    {
        var product = await SeedProductAsync(null);
        var input = Input(product, 2);
        await using var context = fixture.CreateDbContext(new FailBeforeCommit());
        using var controller = Controller(context);
        Assert.IsType<ViewResult>(await controller.AddPurchase(input));
        await using var retryContext = fixture.CreateDbContext();
        Assert.False(await retryContext.Purchases.AnyAsync(p => p.ProductId == product));
        Assert.False(await retryContext.Stocks.AnyAsync(s => s.ProductId == product));
        using var retry = Controller(retryContext);
        Assert.IsType<RedirectToActionResult>(await retry.AddPurchase(input));
        Assert.Equal(2m, await StockAsync(retryContext, product));
    }

    [Theory]
    [InlineData("delete", 2, true)]
    [InlineData("delete", 1, false)]
    [InlineData("reduce", 1, true)]
    [InlineData("reduce", 0, false)]
    [InlineData("transfer", 1, false)]
    public async Task PurchaseDebits_AllowExactZeroAndRejectNegative(string mutation, int stock, bool accepted)
    {
        var destination = await SeedProductAsync(5m);
        var product = await SeedProductAsync(stock);
        var original = await SeedPurchaseAsync(product);
        await using var context = fixture.CreateDbContext();
        using var controller = Controller(context);
        var edit = original.ToAddPurchaseViewModel();
        edit.Quantity = 1m;
        if (mutation == "transfer")
            edit.ProductId = destination;
        var result = mutation == "delete" ? await controller.DeletePurchase(original.Id)
            : await controller.UpdatePurchase(edit);
        if (accepted)
        {
            Assert.IsType<RedirectToActionResult>(result);
            Assert.Null(controller.TempData["Error"]);
        }
        else if (mutation == "delete")
            Assert.NotNull(controller.TempData["Error"]);
        else
            Assert.IsType<ViewResult>(result);
        await using var verify = fixture.CreateDbContext();
        Assert.Equal(accepted ? 0m : stock, await StockAsync(verify, product));
        Assert.Equal(5m, await StockAsync(verify, destination));
        var saved = await verify.Purchases.IgnoreQueryFilters().SingleAsync(p => p.Id == original.Id);
        Assert.Equal(accepted && mutation == "delete", saved.DeleteDate.HasValue);
        Assert.Equal(accepted && mutation == "reduce" ? 1m : 2m, saved.Quantity);
        Assert.Equal(product, saved.ProductId);
    }

    [Fact]
    public async Task PurchaseReversalAndSale_OnlyOneCanConsumeStock()
    {
        var product = await SeedProductAsync(3m);
        var original = await SeedPurchaseAsync(product);
        var gate = new StockWriteGate();
        await using var purchaseContext = fixture.CreateDbContext(gate);
        await using var saleContext = fixture.CreateDbContext(gate);
        using var purchase = Controller(purchaseContext);
        using var sale = new SaleController(saleContext, NullLogger<SaleController>.Instance) { TempData = TempData() };
        await Task.WhenAll(purchase.DeletePurchase(original.Id), sale.AddSale(new AddSaleViewModel
        {
            ProductId = product, Quantity = 2m, Price = 10m, Description = "Competing debit"
        }));
        await using var verify = fixture.CreateDbContext();
        var deleted = await verify.Purchases.IgnoreQueryFilters().AnyAsync(p => p.Id == original.Id && p.DeleteDate != null);
        var sold = await verify.Sales.AnyAsync(s => s.ProductId == product);
        Assert.NotEqual(deleted, sold);
        Assert.Equal(1m, await StockAsync(verify, product));
    }

    [Fact]
    public async Task OutOfBandUpdateWithoutTimestampChange_InvalidatesPurchaseForm()
    {
        var product = await SeedProductAsync(5m);
        var original = await SeedPurchaseAsync(product);
        await using var context = fixture.CreateDbContext();
        await context.Purchases.Where(p => p.Id == original.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Description, "External edit"));
        using var controller = Controller(context);
        var form = original.ToAddPurchaseViewModel();
        form.Quantity = 3m;
        Assert.Equal(409, Assert.IsType<ViewResult>(await controller.UpdatePurchase(form)).StatusCode);
        Assert.Equal(5m, await StockAsync(context, product));
    }

    private sealed class LoseCommitAcknowledgment : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated acknowledgment loss after SQL Server committed.");
    }

    private sealed class FailBeforeCommit : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated connection failure before commit.");
    }

    private async Task<int> SeedProductAsync(decimal? quantity)
    {
        await using var context = fixture.CreateDbContext();
        var product = new Product
        {
            ProductName = "Purchase test", Sku = "PURCHASE-TEST", Price = 10m,
            Category = new Category { CategoryName = "Purchase test" }
        };
        context.Products.Add(product);
        if (quantity is decimal stock)
            context.Stocks.Add(new Stock { Product = product, Quantity = stock });
        await context.SaveChangesAsync();
        return product.Id;
    }

    private async Task<Purchase> SeedPurchaseAsync(int product)
    {
        await using var context = fixture.CreateDbContext();
        var purchase = new Purchase { ProductId = product, Quantity = 2m, UnitPrice = 10m };
        context.Purchases.Add(purchase);
        await context.SaveChangesAsync();
        return purchase;
    }

    private static Task<decimal> StockAsync(ApplicationDbContext context, int product) =>
        context.Stocks.Where(s => s.ProductId == product).Select(s => s.Quantity).SingleAsync();

    private static AddPurchaseViewModel Input(int product, int quantity) =>
        new() { ProductId = product, Quantity = quantity, UnitPrice = 10m, PurchaseDate = DateTime.UtcNow, CreationKey = Guid.NewGuid() };

    private static PurchaseController Controller(ApplicationDbContext context, string userId = "purchase-tester") =>
        new(context, NullLogger<PurchaseController>.Instance)
        {
            TempData = TempData(),
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "test"))
                }
            }
        };

    private static TempDataDictionary TempData() => new(new DefaultHttpContext(), new TestTempDataProvider());
}
