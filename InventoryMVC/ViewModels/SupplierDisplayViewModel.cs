

namespace InventoryMVC.ViewModels;

public class SupplierDisplayViewModel : PaginationViewModel
{
    public IEnumerable<ReadSupplierViewModel> Suppliers { get; set; } = [];
    public string? STerm { get; set; }
}
