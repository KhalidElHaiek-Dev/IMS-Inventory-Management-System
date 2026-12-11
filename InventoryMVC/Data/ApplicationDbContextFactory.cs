using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InventoryMVC.Data;

public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        // Offline model scaffolding. Database execution requires an explicit target.
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=MigrationScaffoldingOnly;Integrated Security=True")
            .Options;

        return new ApplicationDbContext(options);
    }
}
