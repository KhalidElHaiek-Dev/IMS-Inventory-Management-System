using InventoryMVC.Constants;
using InventoryMVC.Data;
using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using InventoryMVC.Mappers;
using InventoryMVC.Models;
using InventoryMVC.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Controllers;

[Authorize(Roles = Roles.Admin)]
public class PurchaseController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<PurchaseController> _logger;

    public PurchaseController(ApplicationDbContext context, ILogger<PurchaseController> logger)
    {
        _context = context;
        _logger = logger;
    }

    public IActionResult Index(DateTime? startDate, DateTime? endDate, string sTerm = "", int page = 1, int limit = 10)
    {
        var purchaseDisplay = new PurchaseDisplayViewModel();
        purchaseDisplay.STerm = sTerm?.Trim();
        var term = purchaseDisplay.STerm?.ToLowerInvariant();
        purchaseDisplay.StartDate = startDate;
        purchaseDisplay.EndDate = endDate;
        try
        {
            var purchaseQuery = _context.Purchases
                .Select(p => new ReadPurchaseViewModel
                {
                    Id = p.Id,
                    CreateDate = p.CreateDate,
                    InvoiceNumber = p.InvoiceNumber,
                    ProductId = p.ProductId ?? 0,
                    ProductName = _context.Products.IgnoreQueryFilters()
                        .Where(product => product.Id == p.ProductId).Select(product => product.ProductName).SingleOrDefault() ?? "",
                    IsProductArchived = _context.Products.IgnoreQueryFilters()
                        .Where(product => product.Id == p.ProductId).Select(product => product.DeleteDate != null).SingleOrDefault(),
                    SupplierName = _context.Suppliers.IgnoreQueryFilters()
                        .Where(supplier => supplier.Id == p.SupplierId).Select(supplier => supplier.SupplierName).SingleOrDefault() ?? "",
                    IsSupplierArchived = _context.Suppliers.IgnoreQueryFilters()
                        .Where(supplier => supplier.Id == p.SupplierId).Select(supplier => supplier.DeleteDate != null).SingleOrDefault(),
                    Description = p.Description,
                    PurchaseDate = p.PurchaseDate,
                    PurchaseOrderNumber = p.PurchaseOrderNumber,
                    Quantity = p.Quantity,
                    ReceivedDate = p.ReceivedDate,
                    SupplierId = p.SupplierId,
                    UnitPrice = p.UnitPrice

                });
            if (!string.IsNullOrEmpty(term))
            {
                purchaseQuery = purchaseQuery.Where(p => p.ProductName.ToLower().Contains(term)
                    || (p.PurchaseOrderNumber ?? "").ToLower().Contains(term)
                    || (p.InvoiceNumber ?? "").ToLower().Contains(term));
            }
            if (startDate is not null)
                purchaseQuery = purchaseQuery.Where(p => p.PurchaseDate >= startDate);
            if (endDate is not null)
                purchaseQuery = purchaseQuery.Where(p => p.PurchaseDate <= endDate);
            int totalRecords = purchaseQuery.Count();
            purchaseDisplay.SetPagination(totalRecords, page, limit);
            purchaseQuery = purchaseQuery
                .OrderByDescending(p => p.PurchaseDate).ThenByDescending(p => p.Id)
                .Skip(purchaseDisplay.Limit * (purchaseDisplay.Page - 1)).Take(purchaseDisplay.Limit);
            purchaseDisplay.Purchases = purchaseQuery.ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Error on fetching categories";
        }
        return View(purchaseDisplay);
    }

    public async Task<IActionResult> AddPurchase()
    {
        var products = await _context.Products.ToListAsync();
        var supplier = await _context.Suppliers.ToListAsync();
        var purchaseViewModel = new AddPurchaseViewModel()
        {
            CreationKey = Guid.NewGuid(),
            ProductList = products.Select(c => new SelectListItem
            {
                Text = c.ProductName,
                Value = c.Id.ToString()
            }).ToList(),
            SupplierList = supplier.Select(s => new SelectListItem
            {
                Text = s.SupplierName,
                Value = s.Id.ToString()
            }).ToList()
        };
        return View(purchaseViewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPurchase(AddPurchaseViewModel purchase)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (User.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(userId) || userId.Length > 128)
            return Forbid();

        var products = await _context.Products.ToListAsync();
        var supplier = await _context.Suppliers.ToListAsync();

        purchase.ProductList = products.Select(c => new SelectListItem
            {
                Text = c.ProductName,
                Value = c.Id.ToString()
            }).ToList();
        purchase.SupplierList = supplier.Select(s => new SelectListItem
            {
                Text = s.SupplierName,
                Value = s.Id.ToString()
            }).ToList();

        if (purchase.CreationKey is not Guid key || key == Guid.Empty)
            ModelState.AddModelError(nameof(purchase.CreationKey), "Reopen the purchase form to obtain a valid request key.");
        if (!ModelState.IsValid || purchase.CreationKey is not Guid requestKey)
            return View(purchase);

        var entry = purchase.ToPurchase();
        entry.Quantity = decimal.Round(entry.Quantity, 2, MidpointRounding.AwayFromZero);
        entry.UnitPrice = decimal.Round(entry.UnitPrice, 2, MidpointRounding.AwayFromZero);
        // Encode the submitted date, which is stable across retries even when mapping defaults are used.
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1, entry.ProductId, entry.SupplierId,
            PurchaseDate = purchase.PurchaseDate?.Ticks, ReceivedDate = entry.ReceivedDate?.Ticks,
            Quantity = entry.Quantity.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            UnitPrice = entry.UnitPrice.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            entry.Description, entry.PurchaseOrderNumber, entry.InvoiceNumber
        }));
        var replay = await FindReplayAsync(userId, requestKey, fingerprint, purchase);
        if (replay is not null)
            return replay;
        if (entry.Quantity <= 0)
        {
            ModelState.AddModelError(nameof(purchase.Quantity), "Quantity must be positive.");
            return View(purchase);
        }

        try
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var now = DateTime.UtcNow;
            // Stock precedes purchase writes, as it does for edits, deletes and sales.
            if (await AdjustStockAsync(purchase.ProductId, entry.Quantity, now) == 0)
            {
                _context.Stocks.Add(new Stock
                {
                    ProductId = purchase.ProductId,
                    Quantity = entry.Quantity
                });
            }
            entry.Id = 0;
            entry.CreateDate = entry.UpdateDate = now;
            entry.SetCreationRequest(userId, requestKey, fingerprint);
            _context.Purchases.Add(entry);
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["Success"] = "Purchase entry is done";
            return RedirectToAction(nameof(AddPurchase));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Purchase creation did not complete normally.");
            // The transaction is disposed before this read, including after an ambiguous commit.
            try
            {
                replay = await FindReplayAsync(userId, requestKey, fingerprint, purchase);
                if (replay is not null)
                    return replay;
            }
            catch (Exception lookupError)
            {
                _logger.LogWarning(lookupError, "Could not resolve the purchase creation outcome.");
            }
            TempData["Error"] = "Purchase outcome could not be confirmed. Retry this form to keep the same request key.";
            return View(purchase);
        }
    }

    private async Task<IActionResult?> FindReplayAsync(string userId, Guid key, byte[] fingerprint, AddPurchaseViewModel form)
    {
        var receipt = await _context.Purchases.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.CreationUserId == userId && p.CreationKey == key)
            .Select(p => p.CreationFingerprint).SingleOrDefaultAsync();
        if (receipt is null)
            return null;
        if (receipt.AsSpan().SequenceEqual(fingerprint))
        {
            TempData["Success"] = "Purchase entry is done";
            return RedirectToAction(nameof(AddPurchase));
        }
        ModelState.AddModelError(string.Empty, "This request key was already used for a different purchase. Open a new form.");
        var result = View(nameof(AddPurchase), form);
        result.StatusCode = StatusCodes.Status409Conflict;
        return result;
    }

    public async Task<IActionResult> UpdatePurchase(int id)
    {
        var products = await _context.Products.ToListAsync();
        var suppliers = await _context.Suppliers.ToListAsync();

        var purchase = await _context.Purchases.FindAsync(id);
        if (purchase is null)
        {
            throw new InvalidOperationException("Purchase entry does not exists");
        }
        var purchaseViewModel = purchase.ToAddPurchaseViewModel();

        purchaseViewModel.ProductList = products.Select(c => new SelectListItem
        {
            Text = c.ProductName,
            Value = c.Id.ToString(),
            Selected = c.Id == purchase.ProductId,
        }).ToList();
        purchaseViewModel.SupplierList = suppliers.Select(s => new SelectListItem
        {
            Text = s.SupplierName,
            Value = s.Id.ToString(),
            Selected = s.Id == purchase.SupplierId,
        }).ToList();
        return View(purchaseViewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePurchase(AddPurchaseViewModel purchase)
    {
        var products = await _context.Products.ToListAsync();
        var suppliers = await _context.Suppliers.ToListAsync();

        purchase.ProductList = products.Select(c => new SelectListItem
        {
            Text = c.ProductName,
            Value = c.Id.ToString(),
            Selected = c.Id == purchase.ProductId,
        }).ToList();
        purchase.SupplierList = suppliers.Select(s => new SelectListItem
        {
            Text = s.SupplierName,
            Value = s.Id.ToString(),
            Selected = s.Id == purchase.SupplierId,
        }).ToList();

        await using var transaction = await _context.Database.BeginTransactionAsync();

        try
        {
            if (!ModelState.IsValid)
            {
                return View(purchase);
            }

            var quantity = decimal.Round(purchase.Quantity, 2, MidpointRounding.AwayFromZero);
            if (quantity <= 0)
            {
                throw new InvalidOperationException("Quantity can not be <= 0");
            }

            var version = new byte[8];
            if (!Convert.TryFromBase64String(purchase.RowVersion ?? "", version, out var bytesWritten)
                || bytesWritten != version.Length)
            {
                ModelState.AddModelError(nameof(purchase.RowVersion), "The edit token is invalid. Reopen the purchase.");
                return View(purchase);
            }

            var existing = await _context.Purchases.SingleOrDefaultAsync(x => x.Id == purchase.Id);
            if (existing is null)
                return NotFound();
            if (!existing.RowVersion.AsSpan().SequenceEqual(version))
                return EditConflict(purchase);

            var updatedAt = DateTime.UtcNow;
            if (existing.ProductId == purchase.ProductId)
            {
                await RequireStockAdjustmentAsync(purchase.ProductId, quantity - existing.Quantity, updatedAt);
            }
            else if (existing.ProductId is int oldProductId)
            {
                // Acquire both stock write locks in product order.
                var adjustments = new[] { (Id: oldProductId, Delta: -existing.Quantity), (Id: purchase.ProductId, Delta: quantity) };
                foreach (var adjustment in adjustments.OrderBy(x => x.Id))
                    await RequireStockAdjustmentAsync(adjustment.Id, adjustment.Delta, updatedAt);
            }
            else
            {
                throw new InvalidOperationException("Cannot transfer a purchase without an original product.");
            }

            existing.ProductId = purchase.ProductId;
            existing.SupplierId = purchase.SupplierId;
            existing.PurchaseDate = purchase.PurchaseDate ?? updatedAt;
            existing.ReceivedDate = purchase.ReceivedDate;
            existing.PurchaseOrderNumber = purchase.PurchaseOrderNumber;
            existing.InvoiceNumber = purchase.InvoiceNumber;
            existing.Description = purchase.Description;
            existing.Quantity = quantity;
            existing.UnitPrice = purchase.UnitPrice;
            existing.UpdateDate = updatedAt;
            var tracked = _context.Entry(existing);
            tracked.Property(p => p.RowVersion).OriginalValue = version;
            tracked.Property(p => p.UpdateDate).IsModified = true;

            await _context.SaveChangesAsync();

            await transaction.CommitAsync();

            TempData["Success"] = "Purchase entry is updated";
            return RedirectToAction(nameof(Index));
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync();
            return EditConflict(purchase);
        }
        catch (InsufficientPurchaseStockException)
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "Stock is missing or insufficient to apply this purchase adjustment. Check the stock balance before changing the purchased quantity or product.");
            return View(purchase);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Purchase entry can not be updated";
            return View(purchase);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeletePurchase(int id)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync();

        try
        {
            var purchase = await _context.Purchases.SingleOrDefaultAsync(p => p.Id == id);
            if (purchase is null)
            {
                return RedirectToAction(nameof(Index));
            }
            if (purchase.ProductId is not int productId)
                throw new InvalidOperationException("Purchase has no product.");
            var updatedAt = DateTime.UtcNow;
            await RequireStockAdjustmentAsync(productId, -purchase.Quantity, updatedAt);
            purchase.DeleteDate = updatedAt;
            purchase.UpdateDate = updatedAt;
            await _context.SaveChangesAsync();

            await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync();
            TempData["Error"] = "The purchase changed before it could be archived. Review the latest record before trying again.";
        }
        catch (InsufficientPurchaseStockException)
        {
            await transaction.RollbackAsync();
            TempData["Error"] = "This purchase could not be archived because stock is missing or insufficient to reverse it. Review the current stock balance.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Purchase entry could not be deleted";
        }
        return RedirectToAction(nameof(Index));
    }

    private Task<int> AdjustStockAsync(int productId, decimal delta, DateTime updatedAt) =>
        _context.Stocks.Where(s => s.ProductId == productId && (delta >= 0 || s.Quantity >= -delta))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(s => s.Quantity, s => s.Quantity + delta)
                .SetProperty(s => s.UpdateDate, updatedAt));

    private async Task RequireStockAdjustmentAsync(int productId, decimal delta, DateTime updatedAt)
    {
        if (await AdjustStockAsync(productId, delta, updatedAt) != 1)
            throw new InsufficientPurchaseStockException();
    }

    private sealed class InsufficientPurchaseStockException : Exception;

    private ViewResult EditConflict(AddPurchaseViewModel purchase)
    {
        ModelState.AddModelError(string.Empty, "This purchase changed. Reopen it to review the latest version.");
        var result = View(nameof(UpdatePurchase), purchase);
        result.StatusCode = StatusCodes.Status409Conflict;
        return result;
    }
}
