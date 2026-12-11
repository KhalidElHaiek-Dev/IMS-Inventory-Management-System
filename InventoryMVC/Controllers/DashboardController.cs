using InventoryMVC.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using InventoryMVC.Data;
using InventoryMVC.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Controllers;


[Authorize(Roles=Roles.Admin)]
public class DashboardController(ApplicationDbContext db) : Controller
{
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var start = DateTime.UtcNow.Date.AddDays(-6);
        var end = start.AddDays(7);
        var purchased = await db.Purchases.Where(p => p.PurchaseDate >= start && p.PurchaseDate < end)
            .GroupBy(p => p.PurchaseDate.Date)
            .Select(g => new { Day = g.Key, Units = g.Sum(p => p.Quantity) })
            .ToDictionaryAsync(x => x.Day, x => x.Units, cancellationToken);
        var sold = await db.Sales.Where(s => s.SellingDate >= start && s.SellingDate < end)
            .GroupBy(s => s.SellingDate.Date)
            .Select(g => new { Day = g.Key, Units = g.Sum(s => s.Quantity) })
            .ToDictionaryAsync(x => x.Day, x => x.Units, cancellationToken);
        var purchases = await db.Purchases.OrderByDescending(p => p.PurchaseDate).ThenByDescending(p => p.Id)
            .Select(p => new DashboardTransaction(p.PurchaseDate,
                db.Products.IgnoreQueryFilters().Where(product => product.Id == p.ProductId)
                    .Select(product => product.ProductName).FirstOrDefault(), p.Quantity, true,
                db.Products.IgnoreQueryFilters().Where(product => product.Id == p.ProductId)
                    .Select(product => product.DeleteDate != null).FirstOrDefault()))
            .Take(6).ToListAsync(cancellationToken);
        var sales = await db.Sales.OrderByDescending(s => s.SellingDate).ThenByDescending(s => s.Id)
            .Select(s => new DashboardTransaction(s.SellingDate,
                db.Products.IgnoreQueryFilters().Where(product => product.Id == s.ProductId)
                    .Select(product => product.ProductName).FirstOrDefault(), s.Quantity, false,
                db.Products.IgnoreQueryFilters().Where(product => product.Id == s.ProductId)
                    .Select(product => product.DeleteDate != null).FirstOrDefault()))
            .Take(6).ToListAsync(cancellationToken);
        var movement = Enumerable.Range(0, 7).Select(offset => start.AddDays(offset))
            .Select(day => new DashboardMovement(day, purchased.GetValueOrDefault(day), sold.GetValueOrDefault(day))).ToArray();
        return View(new DashboardViewModel(await db.Products.CountAsync(cancellationToken),
            await db.Stocks.SumAsync(s => s.Quantity, cancellationToken),
            movement, purchases.Concat(sales).OrderByDescending(t => t.Date).Take(6).ToArray()));
    }
}
