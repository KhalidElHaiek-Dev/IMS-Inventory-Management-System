using InventoryMVC.Mappers;
using InventoryMVC.ViewModels;
using InventoryMVC.Data;
using InventoryMVC.Constants;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Controllers;

[Authorize(Roles = Roles.Admin)]
public class ProductController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<ProductController> _logger;

    public ProductController(ApplicationDbContext context, ILogger<ProductController> logger)
    {
        _context = context;
        _logger = logger;
    }
    public async Task<IActionResult> Index(string sTerm = "", int page = 1, int limit = 10)
    {
        var productDisplay = new ProductDisplayViewModel();
        productDisplay.STerm = sTerm?.Trim();
        var term = productDisplay.STerm?.ToLowerInvariant();
        try
        {
            var productsQuery = _context.Products.Select(x => new ReadProductViewModel
            {
                Id = x.Id,
                CategoryId = x.CategoryId,
                CategoryName = _context.Categories.IgnoreQueryFilters()
                    .Where(category => category.Id == x.CategoryId).Select(category => category.CategoryName).Single(),
                IsCategoryArchived = _context.Categories.IgnoreQueryFilters()
                    .Where(category => category.Id == x.CategoryId).Select(category => category.DeleteDate != null).Single(),
                Price = x.Price,
                ProductName = x.ProductName,
                CreateDate = x.CreateDate,
                Sku = x.Sku,
                SupplierId = x.SupplierId,
            });
            if (!string.IsNullOrEmpty(term))
            {
                productsQuery = productsQuery.Where(p => p.ProductName.ToLower().Contains(term) || p.Sku.ToLower().Contains(term));
            }
            int totalRecords = productsQuery.Count();
            productDisplay.SetPagination(totalRecords, page, limit);
            productsQuery = productsQuery
                .OrderBy(p => p.ProductName).ThenBy(p => p.Id)
                .Skip(productDisplay.Limit * (productDisplay.Page - 1)).Take(productDisplay.Limit);
            productDisplay.Products = await productsQuery.ToListAsync();

        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Error on fetching Categories";
        }
        return View(productDisplay);
    }

    [HttpGet]
    public async Task<IActionResult> AddProduct()
    {
        var categories = await _context.Categories.ToListAsync();
        //var suppliers = await _context.Suppliers.ToListAsync();
        var productViewModel = new AddProductViewModel()
        {
            CategoryList = categories.Select(c => new SelectListItem
            {
                Text = c.CategoryName,
                Value = c.Id.ToString(),
            }).ToList()
            //SupplierList = suppliers.Select(s=> new SelectListItem
            //{ 
            //  Text = s.SupplierName,
            //  Value = s.Id.ToString()
            //}).ToList()
        };

        return View(productViewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddProduct(AddProductViewModel product)
    {
        var categories = await _context.Categories.ToListAsync();
        //var suppliers = await _context.Suppliers.ToListAsync();
        var productViewModel = new AddProductViewModel()
        {
            CategoryList = categories.Select(c => new SelectListItem
            {
                Text = c.CategoryName,
                Value = c.Id.ToString(),
            }).ToList()
            //SupplierList = suppliers.Select(s=> new SelectListItem
            //{ 
            //  Text = s.SupplierName,
            //  Value = s.Id.ToString()
            //}).ToList()
        };
        try
        {
            if (!ModelState.IsValid)
            {
                return View(productViewModel);
            }
            _context.Products.Add(product.ToProduct());
            await _context.SaveChangesAsync();
            TempData["Success"] = "Product Added";
            return RedirectToAction(nameof(AddProduct));
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Error on adding product";
            _logger.LogError(ex.Message);
            return View(productViewModel);
        }
    }

    [HttpGet]
    public async Task<IActionResult> UpdateProduct(int id)
    {
        var categories = await _context.Categories.ToListAsync();
        //var suppliers = await _context.Suppliers.ToListAsync(); 

        var product = await _context.Products.FindAsync(id);
        if (product is null)
        {
            throw new InvalidOperationException("Product does not exists");
        }
        var productViewModel = product.ToAddProductViewModel();
        productViewModel.CategoryList = categories.Select(c => new SelectListItem
        {
            Text = c.CategoryName,
            Value = c.Id.ToString(),
            Selected = c.Id == product.CategoryId,
        }).ToList();
        //productViewModel.SupplierList = suppliers.Select(c => new SelectListItem
        //{
        //    Text = c.SupplierName,
        //    Value = c.Id.ToString(),
        //    Selected = c.Id == product.SupplierId
        //}).ToList();
        return View(productViewModel);

    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateProduct(AddProductViewModel product)
    {
        var categories = await _context.Categories.ToListAsync();
        //var suppliers = await _context.Suppliers.ToListAsync(); 

        var productViewModel = new AddProductViewModel()
        {
            CategoryList = categories.Select(c => new SelectListItem
            {
                Text = c.CategoryName,
                Value = c.Id.ToString(),
                Selected = c.Id == product.CategoryId,
            }).ToList()
        };
        //productViewModel.SupplierList = suppliers.Select(c => new SelectListItem
        //{
        //    Text = c.SupplierName,
        //    Value = c.Id.ToString(),
        //    Selected = c.Id == product.SupplierId
        //}).ToList();
        try
        {
            if (!ModelState.IsValid)
            {
                return View(productViewModel);
            }
            var existing = await _context.Products.SingleOrDefaultAsync(x => x.Id == product.Id);
            if (existing is null)
                return NotFound();
            var values = product.ToProduct();
            values.CreateDate = existing.CreateDate;
            values.UpdateDate = DateTime.UtcNow;
            _context.Entry(existing).CurrentValues.SetValues(values);

            await _context.SaveChangesAsync();
            TempData["Success"] = "Product is Updated";
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Product could not be Updated";
            return View(productViewModel);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteProduct(int id)
    {
        try
        {
            var product = await _context.Products.FindAsync(id);
            if (product is null)
            {
                throw new InvalidOperationException("Product does not exists");
            }
            product.DeleteDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Product could not be deleted";

        }
        return RedirectToAction(nameof(Index));
    }
}
