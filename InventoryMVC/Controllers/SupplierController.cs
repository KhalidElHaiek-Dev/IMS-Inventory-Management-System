using InventoryMVC.Constants;
using InventoryMVC.Data;
using InventoryMVC.Mappers;
using InventoryMVC.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Controllers;

[Authorize(Roles = Roles.Admin)]
public class SupplierController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<SupplierController> _logger;

    public SupplierController(ApplicationDbContext context, ILogger<SupplierController> logger)
    {
        _context = context;
        _logger = logger;
    }

    public IActionResult Index(string sTerm = "", int page = 1, int limit = 10)
    {
        var supplierDisplayViewModel = new SupplierDisplayViewModel();
        supplierDisplayViewModel.STerm = sTerm?.Trim();
        var term = supplierDisplayViewModel.STerm?.ToLowerInvariant();
        try
        {
            var suppliersQuery = _context.Suppliers.AsQueryable();
            if (!string.IsNullOrEmpty(term))
            {
                suppliersQuery = suppliersQuery.Where(c => c.SupplierName.ToLower().Contains(term));
            }
            int totalRecords = suppliersQuery.Count();
            supplierDisplayViewModel.SetPagination(totalRecords, page, limit);
            suppliersQuery = suppliersQuery
                .OrderBy(s => s.SupplierName).ThenBy(s => s.Id)
                .Skip(supplierDisplayViewModel.Limit * (supplierDisplayViewModel.Page - 1))
                .Take(supplierDisplayViewModel.Limit);
            supplierDisplayViewModel.Suppliers = suppliersQuery.Select(s => s.ToReadSupplierViewModel()).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Error on fetching suppliers";
        }
        return View(supplierDisplayViewModel);
    }

    [HttpGet]
    public async Task<IActionResult> AddSupplier()
    {
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddSupplier(AddSupplierViewModel supplier)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                return View();
            }
            _context.Suppliers.Add(supplier.ToSupplier());
            await _context.SaveChangesAsync();
            TempData["Success"] = "Supplier added";
            return RedirectToAction(nameof(AddSupplier));
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Error on adding Supplier.";
            _logger.LogError(ex.Message);
            return View();
        }
    }

    [HttpGet]
    public async Task<IActionResult> UpdateSupplier(int id)
    {
        var supplier = await _context.Suppliers.FindAsync(id);
        if (supplier is null)
        {
            throw new InvalidOperationException("Supplier does not exists");
        }
        var supplierViewModel = supplier.ToSupplierViewModel();
        return View(supplierViewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSupplier(AddSupplierViewModel supplier)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                return View();
            }
            var existing = await _context.Suppliers.SingleOrDefaultAsync(x => x.Id == supplier.Id);
            if (existing is null)
                return NotFound();
            var values = supplier.ToSupplier();
            values.CreateDate = existing.CreateDate;
            values.UpdateDate = DateTime.UtcNow;
            _context.Entry(existing).CurrentValues.SetValues(values);

            await _context.SaveChangesAsync();

            TempData["Success"] = "Supplier is updated";
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Supplier could not be updated";
            return View();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSupplier(int id)
    {
        try
        {
            var supplier = await _context.Suppliers.FindAsync(id);
            if (supplier is null)
            {
                throw new InvalidOperationException("Supplier does not exists");
            }
            supplier.DeleteDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Supplier could not be updated";
        }
        return RedirectToAction(nameof(Index));
    }
}
