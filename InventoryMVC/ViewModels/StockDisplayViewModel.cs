
namespace InventoryMVC.ViewModels;

public class StockDisplayViewModel : PaginationViewModel
{
    public IEnumerable<ReadStockViewModel> Stocks { get; set; } = [];
    public string? STerm { get; set; }
}
