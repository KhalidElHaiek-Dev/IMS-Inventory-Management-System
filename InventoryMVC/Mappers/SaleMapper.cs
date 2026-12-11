
using InventoryMVC.Models;
using InventoryMVC.ViewModels;

namespace InventoryMVC.Mappers;

public static class SaleMapper
{
    public static Sale ToSale(this AddSaleViewModel sale)
    {
        return new Sale
        {
            Id = sale.Id,
            CreateDate = sale.CreateDate,
            Description = sale.Description,
            Price = sale.Price,
            ProductId = sale.ProductId,
            Quantity = sale.Quantity,
            SellingDate = sale.SellingDate ?? DateTime.UtcNow,
        };
    }

    public static EditSaleViewModel ToEditSaleViewModel(this Sale sale)
    {
        return new EditSaleViewModel
        {
            RowVersion = Convert.ToBase64String(sale.RowVersion),
            Id = sale.Id,
            CreateDate = sale.CreateDate,
            Description = sale.Description,
            Price = sale.Price,
            ProductId = sale.ProductId,
            Quantity = sale.Quantity,
            SellingDate = sale.SellingDate,
        };
    }
}
