namespace InventoryMVC.ViewModels;

public class CateogoryDisplayViewModel : PaginationViewModel
{
    public IEnumerable<ReadCategoryViewModel> Categories { get; set; } = [];
    public string? STerm { get; set; }
}
