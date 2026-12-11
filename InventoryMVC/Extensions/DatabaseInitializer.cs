using InventoryMVC.Constants;
using InventoryMVC.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using InventoryMVC.Options;
using Microsoft.Extensions.Options;

namespace InventoryMVC.Extensions;

public static class DatabaseInitializer
{
    public static async Task InitializeDatabaseAsync(this WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var logger = app.Logger;
        try
        {

            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            //await dbContext.Database.EnsureCreatedAsync();

            if ((await dbContext.Database.GetPendingMigrationsAsync()).Any())
            {
                throw new InvalidOperationException(
                    "The database schema requires an update. " +
                    "Apply migrations using the provisioning identity " +
                    "before starting the application.");
            }

            // seed roles

            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            foreach (var role in Roles.GetAll)
            {
                if (!await roleManager.RoleExistsAsync(role))
                {
                    throw new InvalidOperationException(
                        $"Required role '{role}' is missing. " +
                        "Run database provisioning before starting the application.");
                }
            }

            var bootstrap = scope.ServiceProvider.GetRequiredService<IOptions<AdminBootstrapOptions>>().Value;

            // seed admin (default user)
            if (app.Environment.IsDevelopment() && bootstrap.Enabled)
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync();

                var lockResult = new Microsoft.Data.SqlClient.SqlParameter("@lockResult", System.Data.SqlDbType.Int)
                {
                    Direction = System.Data.ParameterDirection.Output
                };

                await dbContext.Database.ExecuteSqlRawAsync(
                    """
                    EXEC @lockResult = sys.sp_getapplock
                        @Resource = N'InventoryMVC.AdminBootstrap',
                        @LockMode = N'Exclusive',
                        @LockOwner = N'Transaction',
                        @LockTimeout = 10000;
                    """,
                    lockResult);

                if (lockResult.Value is not int lockStatus || lockStatus < 0)
                {
                    throw new InvalidOperationException("Administrator bootstrap could not acquire its database lock.");
                }

                if (await dbContext.Users.AnyAsync())
                {
                    await transaction.CommitAsync();
                    return;
                }

                var email = bootstrap.Email;
                var password = bootstrap.Password;
                if(string.IsNullOrWhiteSpace(email)|| string.IsNullOrWhiteSpace(password))
                {
                    throw new InvalidOperationException("AdminBootstrap:Email and AdminBootstrap:Password must be Configured.");
                }
                var admin = new ApplicationUser
                {
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true
                };

                var userMgr = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var result = await userMgr.CreateAsync(admin, password);
                if (!result.Succeeded)
                {
                    throw new InvalidOperationException("Administrator bootstrap failed to create the user.");
                }

                var roleResult = await userMgr.AddToRoleAsync(admin, Roles.Admin);
                if (!roleResult.Succeeded)
                {
                    throw new InvalidOperationException("Administrator bootstrap failed to assign the admin role.");
                }
                await transaction.CommitAsync();

                logger.LogInformation($"===User: Admin is created.===");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database initialization failed");
            throw;
        }
    }
}
