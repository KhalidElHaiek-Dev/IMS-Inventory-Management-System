using InventoryMVC.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Data
{

    public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
    {

        public DbSet<Category> Categories { get; set; }
        public DbSet<Product> Products { get; set; }
        public DbSet<Supplier> Suppliers { get; set; }
        public DbSet<Purchase> Purchases { get; set; }
        public DbSet<Sale> Sales { get; set; }
        public DbSet<Stock> Stocks { get; set; }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.Entity<Category>().HasQueryFilter(x => x.DeleteDate == null);
            builder.Entity<Product>().HasQueryFilter(x => x.DeleteDate == null);
            builder.Entity<Supplier>().HasQueryFilter(x => x.DeleteDate == null);
            builder.Entity<Purchase>().HasQueryFilter(x => x.DeleteDate == null);
            var purchase = builder.Entity<Purchase>();
            purchase.Property(x => x.RowVersion).IsRowVersion();
            purchase.Property(x => x.CreationUserId).HasMaxLength(128);
            purchase.Property(x => x.CreationFingerprint).HasColumnType("binary(32)");
            purchase.HasIndex(x => new { x.CreationUserId, x.CreationKey }).IsUnique()
                .HasFilter("[CreationUserId] IS NOT NULL AND [CreationKey] IS NOT NULL");
            purchase.ToTable(table => table.HasCheckConstraint("CK_Purchases_CreationRequest",
                "([CreationUserId] IS NULL AND [CreationKey] IS NULL AND [CreationFingerprint] IS NULL) OR " +
                "([CreationUserId] IS NOT NULL AND [CreationKey] IS NOT NULL AND [CreationFingerprint] IS NOT NULL)"));
            builder.Entity<Sale>().HasQueryFilter(x => x.DeleteDate == null);
            builder.Entity<Sale>().Property(x => x.RowVersion).IsRowVersion();
            builder.Entity<Stock>().HasQueryFilter(x => x.DeleteDate == null);
            builder.Entity<Stock>().ToTable(table =>
                table.HasCheckConstraint("CK_Stocks_Quantity_Nonnegative", "[Quantity] >= 0"));
            base.OnModelCreating(builder);

            const int keyLength = 128;
            builder.Entity<ApplicationUser>().Property(user => user.Id).HasMaxLength(keyLength);
            builder.Entity<IdentityRole>().Property(role => role.Id).HasMaxLength(keyLength);
            builder.Entity<IdentityUserLogin<string>>(login =>
            {
                login.Property(x => x.LoginProvider).HasMaxLength(keyLength);
                login.Property(x => x.ProviderKey).HasMaxLength(keyLength);
            });
            builder.Entity<IdentityUserToken<string>>(token =>
            {
                token.Property(x => x.LoginProvider).HasMaxLength(keyLength);
                token.Property(x => x.Name).HasMaxLength(keyLength);
            });
        }

    }
}
