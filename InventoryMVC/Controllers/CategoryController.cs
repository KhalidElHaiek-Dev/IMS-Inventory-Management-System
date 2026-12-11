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
public class CategoryController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<CategoryController> _logger;

    public CategoryController(ApplicationDbContext context, ILogger<CategoryController> logger)
    {
        _context = context;
        _logger = logger;
    }

    public IActionResult Index(string sTerm = "", int page = 1, int limit = 10)
    {
        var categoryDisplay = new CateogoryDisplayViewModel();
        categoryDisplay.STerm = sTerm?.Trim();
        var term = categoryDisplay.STerm?.ToLowerInvariant();
        try
        {
            var categoriesQuery = _context.Categories.Include(c => c.CategoryNavigation).Select(c => new ReadCategoryViewModel
            {
                CategoryName = c.CategoryName,
                CategoryId = c.CategoryId,
                Id = c.Id,
                ParentCategory = c.CategoryNavigation != null ? c.CategoryNavigation.CategoryName : ""
            });
            if (!string.IsNullOrEmpty(term))
            {
                categoriesQuery = categoriesQuery.Where(c => c.CategoryName.ToLower().Contains(term));
            }
            int totalRecords = categoriesQuery.Count();
            categoryDisplay.SetPagination(totalRecords, page, limit);
            categoriesQuery = categoriesQuery
                .OrderBy(c => c.CategoryName).ThenBy(c => c.Id)
                .Skip(categoryDisplay.Limit * (categoryDisplay.Page - 1)).Take(categoryDisplay.Limit);
            categoryDisplay.Categories = categoriesQuery.ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Error on fetching Categories";

        }


        return View(categoryDisplay);
    }

    [HttpGet]
    public async Task<IActionResult> AddCategory()
    {

        var categories = await _context.Categories.ToListAsync();
        var categoryViewModel = new AddCategoryViewModel()
        {
            CategoryList = categories.Select(c => new SelectListItem
            {
                Text = c.CategoryName,
                Value = c.Id.ToString(),
            }).ToList(),
        };
        return View(categoryViewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddCategory(AddCategoryViewModel category)
    {
        var categories = await _context.Categories.ToListAsync();
        var categoryViewModel = new AddCategoryViewModel()
        {
            CategoryList = categories.Select(c => new SelectListItem
            {
                Text = c.CategoryName,
                Value = c.Id.ToString(),
            }).ToList(),
        };
        try
        {
            if (!ModelState.IsValid)
            {
                return View(categoryViewModel);
            }
            _context.Categories.Add(category.ToCategory());
            await _context.SaveChangesAsync();
            TempData["Success"] = "Category Added";
            return RedirectToAction(nameof(AddCategory));
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Error on adding Category";
            _logger.LogError(ex.Message);
            return View(categoryViewModel);

        }
    }

    [HttpGet]
    public async Task<IActionResult> UpdateCategory(int id)
    {
        var categories = await _context.Categories.ToListAsync();
        var category = await _context.Categories.FindAsync(id);
        if (category is null)
        {
            throw new InvalidOperationException("Category does not exists");
        }
        var categoryViewModel = category.ToAddCategoryViewModel();

        categoryViewModel.CategoryList = categories.Select(c => new SelectListItem
        {
            Text = c.CategoryName,
            Value = c.Id.ToString(),
            Selected = c.Id == category.CategoryId
        }).ToList();
        return View(categoryViewModel);
    }



    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateCategory(AddCategoryViewModel category)
    {
        var categories = await _context.Categories.AsNoTracking().ToListAsync();

        var categoryViewModel = new AddCategoryViewModel()
        {
            CategoryList = categories.Select(c => new SelectListItem
            {
                Text = c.CategoryName,
                Value = c.Id.ToString(),
                Selected = c.Id == category.CategoryId
            }).ToList()
        };
        try
        {
            if (!ModelState.IsValid)
            {
                return View(categoryViewModel);
            }
            var existing = await _context.Categories.SingleOrDefaultAsync(x => x.Id == category.Id);
            if (existing is null)
                return NotFound();
            var values = category.ToCategory();
            values.CreateDate = existing.CreateDate;
            values.UpdateDate = DateTime.UtcNow;
            _context.Entry(existing).CurrentValues.SetValues(values);

            await _context.SaveChangesAsync();

            TempData["Success"] = "Category is updated";
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Category could not be updated";
            return View(categoryViewModel);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCategory(int id)
    {
        try
        {
            var category = await _context.Categories.FindAsync(id);
            if (category is null)
            {
                throw new InvalidOperationException("Category does not exists");
            }
            category.DeleteDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message);
            TempData["Error"] = "Category could not be updated";
        }
        return RedirectToAction(nameof(Index));
    }
}


