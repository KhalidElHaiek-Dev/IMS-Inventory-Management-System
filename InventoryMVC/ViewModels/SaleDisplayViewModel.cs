namespace InventoryMVC.ViewModels;

public class SaleDisplayViewModel : PaginationViewModel
{
    public IEnumerable<ReadSaleViewModel> Sales { get; set; } = [];
    public string? STerm { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
}
