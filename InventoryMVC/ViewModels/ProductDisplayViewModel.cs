namespace InventoryMVC.ViewModels;

public class ProductDisplayViewModel : PaginationViewModel
{
    public IEnumerable<ReadProductViewModel> Products { get; set; } = [];
    public string? STerm { get; set; }
}
