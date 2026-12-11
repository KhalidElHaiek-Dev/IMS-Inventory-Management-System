using System.ComponentModel.DataAnnotations;

namespace InventoryMVC.ViewModels;

public class ReadProductViewModel
{
    public int Id { get; set; }

    public DateTime CreateDate { get; set; }

    [Required]
    [MaxLength(100)]
    public string ProductName { get; set; } = null!;

    public int CategoryId { get; set; }

    public decimal Price { get; set; }

    public int? SupplierId { get; set; }

    [Required]
    [MaxLength(200)]
    public string Sku { get; set; } = null!;
    public string CategoryName { get; set; } = null!;
    public bool IsCategoryArchived { get; set; }
    //public string? SupplierName { get; set; }
}
