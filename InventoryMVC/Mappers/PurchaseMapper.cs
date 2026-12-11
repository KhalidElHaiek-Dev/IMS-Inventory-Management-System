using InventoryMVC.Models;
using InventoryMVC.ViewModels;
using Microsoft.CodeAnalysis.CSharp.Syntax;


namespace InventoryMVC.Mappers;

public static class PurchaseMapper
{
    public static Purchase ToPurchase(this AddPurchaseViewModel purchase)
    {
        return new Purchase
        {
            Id = purchase.Id,
            PurchaseDate = purchase.PurchaseDate ?? DateTime.UtcNow,
            PurchaseOrderNumber = purchase.PurchaseOrderNumber,
            CreateDate = purchase.CreateDate,
            InvoiceNumber = purchase.InvoiceNumber,
            UnitPrice = purchase.UnitPrice,
            Description = purchase.Description,
            ProductId = purchase.ProductId,
            SupplierId = purchase.SupplierId,
            Quantity = purchase.Quantity,
            ReceivedDate = purchase.ReceivedDate,

        };
    }

    public static AddPurchaseViewModel ToAddPurchaseViewModel(this Purchase purchase)
    {
        return new AddPurchaseViewModel
        {
            Id = purchase.Id,
            RowVersion = Convert.ToBase64String(purchase.RowVersion),
            PurchaseDate = purchase.PurchaseDate,
            PurchaseOrderNumber = purchase.PurchaseOrderNumber,
            CreateDate = purchase.CreateDate,
            InvoiceNumber = purchase.InvoiceNumber,
            UnitPrice = purchase.UnitPrice,
            Description = purchase.Description,
            ProductId = purchase.ProductId ?? 0,
            SupplierId = purchase.SupplierId,
            Quantity = purchase.Quantity,
            ReceivedDate = purchase.ReceivedDate

        };
    }
}
