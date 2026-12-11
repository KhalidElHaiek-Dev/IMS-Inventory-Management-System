namespace InventoryMVC.Options;

public sealed class AdminBootstrapOptions
{
    public const string SectionName = "AdminBootstrap";
    public bool Enabled { get; set; } = false;
    public string? Email { get; set; }
    public string? Password { get; set; }
}
