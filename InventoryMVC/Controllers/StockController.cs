
using InventoryMVC.Constants;
using InventoryMVC.Data;
using Microsoft.AspNetCore.Authorization;
using InventoryMVC.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Controllers;

[Authorize(Roles = Roles.Admin)]
public class StockController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<StockController> _logger;
    public StockController(ApplicationDbContext context, ILogger<StockController> logger)
    {
        _context = context;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string sTerm = "", int page = 1, int limit = 10)
    {
        var stockDisplay = new StockDisplayViewModel();
        stockDisplay.STerm = sTerm?.Trim();
        var term = stockDisplay.STerm?.ToLowerInvariant();
        try
        {
            var stockQuery = _context.Stocks
                .Select(x => new ReadStockViewModel
                {
                    Id = x.Id,
                    CreateDate = x.CreateDate,
                    ProductId = x.ProductId,
                    Quantity = x.Quantity,
                    ProductName = _context.Products.IgnoreQueryFilters()
                        .Where(product => product.Id == x.ProductId).Select(product => product.ProductName).SingleOrDefault() ?? "",
                    IsProductArchived = _context.Products.IgnoreQueryFilters()
                        .Where(product => product.Id == x.ProductId).Select(product => product.DeleteDate != null).SingleOrDefault()
                });
            if (!string.IsNullOrEmpty(term))
            {
                stockQuery = stockQuery.Where(p => p.ProductName.ToLower().Contains(term));
            }
            int totalRecords = stockQuery.Count();
            stockDisplay.SetPagination(totalRecords, page, limit);
            stockQuery = stockQuery
                .OrderBy(s => s.ProductName).ThenBy(s => s.Id)
                .Skip(stockDisplay.Limit * (stockDisplay.Page - 1)).Take(stockDisplay.Limit);
            stockDisplay.Stocks = await stockQuery.ToListAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Error on fetching stocks";
        }
        return View(stockDisplay);
    }
}
