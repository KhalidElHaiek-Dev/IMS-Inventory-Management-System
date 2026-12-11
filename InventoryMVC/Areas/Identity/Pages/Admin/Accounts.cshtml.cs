using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using InventoryMVC.Constants;
using InventoryMVC.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace InventoryMVC.Areas.Identity.Pages.Admin;

[Authorize(Roles = global::InventoryMVC.Constants.Roles.Admin)]
public sealed class AccountsModel(
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole> roles) : PageModel
{
    [BindProperty]
    public CreateInput Create { get; set; } = new();

    public IReadOnlyList<string> AvailableRoles { get; } = global::InventoryMVC.Constants.Roles.GetAll.ToArray();
    public IEnumerable<SelectListItem> RoleOptions => AvailableRoles.Select(role => new SelectListItem(role, role));
    public List<AccountRow> Accounts { get; private set; } = [];
    public string? RecoveryLink { get; private set; }

    public sealed class CreateInput
    {
        [Required, EmailAddress]
        public string Email { get; set; } = "";

        [Required]
        public string Role { get; set; } = global::InventoryMVC.Constants.Roles.Account;
    }

    public sealed record AccountRow(string Id, string Email, string Role);

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!IsKnownRole(Create.Role))
            ModelState.AddModelError(nameof(Create.Role), "Select a valid role.");
        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        var email = Create.Email.Trim();
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        var temporaryPassword = "A9!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var created = await users.CreateAsync(user, temporaryPassword);
        if (!created.Succeeded)
        {
            AddErrors(created);
            await LoadAsync();
            return Page();
        }

        var assigned = await users.AddToRoleAsync(user, Create.Role);
        if (!assigned.Succeeded)
        {
            await users.DeleteAsync(user);
            AddErrors(assigned);
            await LoadAsync();
            return Page();
        }

        RecoveryLink = await CreateRecoveryLinkAsync(user);
        Create = new();
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostRecoveryAsync(string userId)
    {
        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return NotFound();

        var stampUpdated = await users.UpdateSecurityStampAsync(user);
        if (!stampUpdated.Succeeded)
            throw new InvalidOperationException("Recovery link issuance failed.");
        RecoveryLink = await CreateRecoveryLinkAsync(user);
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostRoleAsync(string userId, string role)
    {
        if (!IsKnownRole(role))
            return BadRequest();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await AcquireAccountLockAsync();
        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return NotFound();

        var currentRoles = await users.GetRolesAsync(user);
        var isAdmin = currentRoles.Contains(global::InventoryMVC.Constants.Roles.Admin, StringComparer.Ordinal);
        if (isAdmin && role != global::InventoryMVC.Constants.Roles.Admin)
        {
            if (users.GetUserId(User) == user.Id)
            {
                ModelState.AddModelError(string.Empty, "You cannot remove your own administrator role.");
                await LoadAsync();
                return Page();
            }

            var adminRoleId = await roles.Roles
                .Where(item => item.NormalizedName == global::InventoryMVC.Constants.Roles.Admin.ToUpper())
                .Select(item => item.Id)
                .SingleAsync();
            var adminCount = await db.UserRoles.CountAsync(item => item.RoleId == adminRoleId);
            if (adminCount <= 1)
            {
                ModelState.AddModelError(string.Empty, "The final administrator role cannot be removed.");
                await LoadAsync();
                return Page();
            }
        }

        var managedRoles = currentRoles.Where(IsKnownRole).ToArray();
        if (managedRoles.Length > 0)
        {
            var removed = await users.RemoveFromRolesAsync(user, managedRoles);
            if (!removed.Succeeded)
                throw new InvalidOperationException("Role update failed.");
        }
        var added = await users.AddToRoleAsync(user, role);
        if (!added.Succeeded)
            throw new InvalidOperationException("Role update failed.");
        var stampUpdated = await users.UpdateSecurityStampAsync(user);
        if (!stampUpdated.Succeeded)
            throw new InvalidOperationException("Role update failed.");
        await transaction.CommitAsync();
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        Accounts = [];
        foreach (var user in await users.Users.OrderBy(item => item.Email).ToListAsync())
        {
            var assigned = await users.GetRolesAsync(user);
            Accounts.Add(new(user.Id, user.Email ?? user.UserName ?? user.Id,
                assigned.FirstOrDefault(IsKnownRole) ?? "Unassigned"));
        }
    }

    private async Task<string> CreateRecoveryLinkAsync(ApplicationUser user)
    {
        var code = await users.GeneratePasswordResetTokenAsync(user);
        code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code));
        return Url.Page("/Account/ResetPassword", null, new { area = "Identity", code }, Request.Scheme)!;
    }

    private async Task AcquireAccountLockAsync()
    {
        var result = new SqlParameter("@result", System.Data.SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        await db.Database.ExecuteSqlRawAsync(
            "EXEC @result = sys.sp_getapplock @Resource=N'InventoryMVC.AccountRoles', @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=10000;",
            result);
        if (result.Value is not int status || status < 0)
            throw new InvalidOperationException("Account role update could not acquire its database lock.");
    }

    private bool IsKnownRole(string role) => AvailableRoles.Contains(role, StringComparer.Ordinal);

    private void AddErrors(IdentityResult result)
    {
        foreach (var error in result.Errors)
            ModelState.AddModelError(string.Empty, error.Description);
    }
}
