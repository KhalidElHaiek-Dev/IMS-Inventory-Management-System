using InventoryMVC.Constants;
using InventoryMVC.Data;
using System.Data;
using InventoryMVC.Mappers;
using InventoryMVC.Models;
using InventoryMVC.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Controllers;

[Authorize(Roles = Roles.Admin)]
public class SaleController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<SaleController> _logger;

    public SaleController(ApplicationDbContext context, ILogger<SaleController> logger)
    {
        _context = context;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Index(DateTime? startDate, DateTime? endDate, int page = 1, int limit = 10, string sTerm = "")
    {
        var saleDisplay = new SaleDisplayViewModel();
        saleDisplay.STerm = sTerm?.Trim();
        var term = saleDisplay.STerm?.ToLowerInvariant();
        saleDisplay.StartDate = startDate;
        saleDisplay.EndDate = endDate;
        try
        {
            var saleQuery = _context.Sales
                .Select(s => new ReadSaleViewModel
                {
                    Id = s.Id,
                    CreateDate = s.CreateDate,
                    ProductId = s.ProductId,
                    ProductName = _context.Products.IgnoreQueryFilters()
                        .Where(p => p.Id == s.ProductId).Select(p => p.ProductName).Single(),
                    IsProductArchived = _context.Products.IgnoreQueryFilters()
                        .Where(p => p.Id == s.ProductId).Select(p => p.DeleteDate != null).Single(),
                    Description = s.Description ?? "",
                    Price = s.Price,
                    Quantity = s.Quantity,
                    SellingDate = s.SellingDate
                });
            if (!string.IsNullOrEmpty(term))
                saleQuery = saleQuery.Where(s => s.ProductName.ToLower().Contains(term));
            if (startDate is not null)
                saleQuery = saleQuery.Where(s => s.SellingDate >= startDate);
            if (endDate is not null)
                saleQuery = saleQuery.Where(s => s.SellingDate <= endDate);
            int totalRecords = saleQuery.Count();
            saleDisplay.SetPagination(totalRecords, page, limit);
            saleQuery = saleQuery
                .OrderByDescending(s => s.SellingDate).ThenByDescending(s => s.Id)
                .Skip(saleDisplay.Limit * (saleDisplay.Page - 1)).Take(saleDisplay.Limit);
            saleDisplay.Sales = saleQuery.ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Error on fetching categories";
        }
        return View(saleDisplay);
    }

    [HttpGet]
    public async Task<IActionResult> AddSale()
    {
        var products = await _context.Products.ToListAsync();
        var saleViewModel = new AddSaleViewModel()
        {
            ProductList = products.Select(c => new SelectListItem
            {
                Text = c.ProductName,
                Value = c.Id.ToString()
            }).ToList()
        };
        return View(saleViewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddSale(AddSaleViewModel sale)
    {
        var products = await _context.Products.ToListAsync();
        var saleViewModel = new AddSaleViewModel()
        {
            ProductList = products.Select(c => new SelectListItem
            {
                Text = c.ProductName,
                Value = c.Id.ToString()
            }).ToList()
        };
        await using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            if (!ModelState.IsValid)
            {
                return View(saleViewModel);
            }

            if (sale.Quantity <= 0)
            {
                ModelState.AddModelError(nameof(sale.Quantity), "Enter a quantity greater than zero.");
                return View(saleViewModel);
            }

            var affectedRows = await _context.Stocks.Where(s => s.ProductId == sale.ProductId && s.Quantity >= sale.Quantity).
                ExecuteUpdateAsync(setters => setters.SetProperty(s => s.Quantity, s => s.Quantity - sale.Quantity).
                SetProperty(s => s.UpdateDate, DateTime.UtcNow));
            if (affectedRows != 1)
            {
                ModelState.AddModelError(nameof(sale.Quantity), "There is not enough available stock for this sale. Check the stock balance and reduce the quantity.");
                return View(saleViewModel);
            }

            _context.Sales.Add(sale.ToSale());
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["Success"] = "Sale entry is done";
            return RedirectToAction(nameof(AddSale));
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Error on adding sale entry.";
            _logger.LogError(ex.Message);
            return View(saleViewModel);
        }
    }

    [HttpGet]
    public async Task<IActionResult> UpdateSale(int id)
    {
        var products = await _context.Products.ToListAsync();
        var sale = await _context.Sales.FindAsync(id);
        if (sale is null)
        {
            throw new InvalidOperationException("Sale entry does not exists");
        }
        var saleViewModel = sale.ToEditSaleViewModel();

        saleViewModel.ProductList = products.Select(c => new SelectListItem
        {
            Text = c.ProductName,
            Value = c.Id.ToString(),
            Selected = c.Id == sale.ProductId,
        }).ToList();
        return View(saleViewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSale(EditSaleViewModel sale)
    {
        var products = await _context.Products.ToListAsync();

        sale.ProductList = products.Select(c => new SelectListItem
        {
            Text = c.ProductName,
            Value = c.Id.ToString(),
            Selected = c.Id == sale.ProductId,
        }).ToList();

        var submittedVersion = new byte[8];
        if (!Convert.TryFromBase64String(sale.RowVersion ?? "", submittedVersion, out var bytesWritten)
            || bytesWritten != submittedVersion.Length)
        {
            ModelState.AddModelError(nameof(sale.RowVersion), "The edit token is invalid. Reopen the sale before saving.");
            return View(sale);
        }

        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        try
        {
            if (!ModelState.IsValid)
            {
                return View(sale);
            }

            if (sale.Quantity <= 0)
            {
                ModelState.AddModelError(nameof(sale.Quantity), "Enter a quantity greater than zero.");
                return View(sale);
            }

            var existingSale = await _context.Sales.FirstOrDefaultAsync(x => x.Id == sale.Id);

            if (existingSale is null)
            {
                return NotFound();
            }

            if (!existingSale.RowVersion.AsSpan().SequenceEqual(submittedVersion))
                return SaleEditConflict(sale);

            if (sale.ProductId != existingSale.ProductId)
            {
                ModelState.AddModelError(nameof(sale.ProductId), "The product cannot be changed after a sale is recorded.");
                return View(sale);
            }

            var delta = sale.Quantity - existingSale.Quantity;
            var updatedAt = DateTime.UtcNow;
            var affectedRows = await _context.Stocks
                .Where(s => s.ProductId == existingSale.ProductId && (delta <= 0 || s.Quantity >= delta))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.Quantity, s => s.Quantity - delta)
                    .SetProperty(s => s.UpdateDate, updatedAt));

            if (affectedRows != 1)
            {
                ModelState.AddModelError(nameof(sale.Quantity), "Stock is missing or insufficient for this adjustment. Check the stock balance and review the quantity.");
                return View(sale);
            }

            existingSale.Quantity = sale.Quantity;
            existingSale.Price = sale.Price;
            existingSale.SellingDate = sale.SellingDate ?? updatedAt;
            existingSale.Description = sale.Description;
            existingSale.UpdateDate = updatedAt;
            var entry = _context.Entry(existingSale);
            entry.Property(s => s.RowVersion).OriginalValue = submittedVersion;
            entry.Property(s => s.UpdateDate).IsModified = true;

            await _context.SaveChangesAsync();

            await transaction.CommitAsync();

            TempData["Success"] = "Sale entry is updated";
            return RedirectToAction(nameof(Index));
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync();
            return SaleEditConflict(sale);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Sale entry can not be updated";
            return View(sale);
        }
    }

    private ViewResult SaleEditConflict(EditSaleViewModel sale)
    {
        ModelState.AddModelError(string.Empty, "This sale changed while you were editing it. Reopen the sale to review the latest version.");
        var result = View(nameof(UpdateSale), sale);
        result.StatusCode = StatusCodes.Status409Conflict;
        return result;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSale(int id)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync();

        try
        {
            var sale = await _context.Sales.FindAsync(id);
            if (sale is null)
            {
                throw new InvalidOperationException("Sale does not exists");
            }
            sale.DeleteDate = DateTime.UtcNow;

            var restoredRows = await _context.Stocks.Where(s => s.ProductId == sale.ProductId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.Quantity, s => s.Quantity + sale.Quantity));
            if (restoredRows != 1)
            {
                throw new InvalidOperationException("Can not update the product stock, because product stock does not exist.");
            }
            await _context.SaveChangesAsync();

            await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync();
            TempData["Error"] = "The sale changed before it could be archived. Review the latest record before trying again.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Sale entry could not be deleted";
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> GetProductPrice(int productId)
    {
        var product = await _context.Products.FindAsync(productId);
        if (product is null) return NotFound();
        return Json(new { price = product.Price });
    }
}
