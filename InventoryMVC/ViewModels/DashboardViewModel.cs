namespace InventoryMVC.ViewModels;

public sealed record DashboardMovement(DateTime Day, decimal Purchased, decimal Sold);
public sealed record DashboardTransaction(DateTime Date, string? Product, decimal Quantity, bool IsPurchase,
    bool IsProductArchived);
public sealed record DashboardViewModel(int Products, decimal OnHand,
    IReadOnlyList<DashboardMovement> Movement, IReadOnlyList<DashboardTransaction> Recent);
