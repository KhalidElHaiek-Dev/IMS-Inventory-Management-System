namespace InventoryMVC.Models;

public class Purchase
{
    public byte[] RowVersion { get; private set; } = null!;
    public string? CreationUserId { get; private set; }
    public Guid? CreationKey { get; private set; }
    public byte[]? CreationFingerprint { get; private set; }

    public void SetCreationRequest(string userId, Guid key, byte[] fingerprint)
    {
        if (CreationKey.HasValue)
            throw new InvalidOperationException("The creation request is already assigned.");

        CreationUserId = userId;
        CreationKey = key;
        CreationFingerprint = fingerprint;
    }
    public int Id { get; set; }

    public DateTime CreateDate { get; set; } = DateTime.UtcNow;

    public DateTime UpdateDate { get; set; } = DateTime.UtcNow;

    public DateTime? DeleteDate { get; set; }

    public int? ProductId { get; set; }

    public int? SupplierId { get; set; } // Should not present here, it is already in product table. I am not going to remove it. Just leave it null.

    public DateTime PurchaseDate { get; set; }

    public decimal Quantity { get; set; }

    public string? Description { get; set; }

    public decimal UnitPrice { get; set; }

    public string? PurchaseOrderNumber { get; set; }

    public string? InvoiceNumber { get; set; }

    public DateTime? ReceivedDate { get; set; }

    public Product? Product { get; set; } = null!;

    public Supplier? Supplier { get; set; } = null!;  // not needed here
}
