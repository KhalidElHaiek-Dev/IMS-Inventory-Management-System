namespace InventoryMVC.ViewModels;

public class PurchaseDisplayViewModel : PaginationViewModel
{
    public IEnumerable<ReadPurchaseViewModel> Purchases { get; set; } = [];
    public string? STerm { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
}
