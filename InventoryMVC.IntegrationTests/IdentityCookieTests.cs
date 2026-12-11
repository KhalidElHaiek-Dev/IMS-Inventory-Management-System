using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using InventoryMVC.Constants;
using InventoryMVC.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class IdentityCookieTests(SqlServerTestFixture fixture)
    : IClassFixture<SqlServerTestFixture>, IAsyncLifetime
{
    private const string Account = "/Identity/Account/";
    private InventoryHttpFactory _host = null!;

    public async Task InitializeAsync() => _host = await InventoryHttpFactory.CreateAsync(fixture, useTestIdentity: false);
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData(Roles.Admin, "//offsite.invalid")]
    [InlineData(Roles.Manager, "/Dashboard/Index")]
    public async Task CookieSignIn_AuthorizesRolesAndLogoutRequiresAntiforgery(string role, string returnUrl)
    {
        var (email, password) = await CreateUserAsync(role);
        using var client = _host.CreateActorClient();
        using var initial = await client.GetAsync("/Stock/Index");
        Assert.Equal(HttpStatusCode.Redirect, initial.StatusCode);
        Assert.Equal(Account + "Login", initial.Headers.Location?.AbsolutePath);

        using var login = await LoginAsync(client, email, password, returnUrl);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/Dashboard/Index", login.Headers.Location?.OriginalString);
        Assert.True(login.Headers.TryGetValues("Set-Cookie", out var cookies));
        var applicationCookie = cookies!.SingleOrDefault(c => c.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal));
        Assert.True(applicationCookie is not null, "The real Identity application cookie was not issued.");
        foreach (var flag in new[] { "; secure", "; httponly", "; samesite=lax" })
            Assert.True(applicationCookie!.Contains(flag, StringComparison.OrdinalIgnoreCase), $"Cookie flag missing: {flag}");

        using var stock = await client.GetAsync("/Stock/Index");
        if (role == Roles.Manager)
        {
            Assert.Equal(HttpStatusCode.Redirect, stock.StatusCode);
            Assert.Equal(Account + "AccessDenied", stock.Headers.Location?.AbsolutePath);
            return;
        }

        Assert.Equal(HttpStatusCode.OK, stock.StatusCode);
        using var logoutGet = await client.GetAsync(Account + "Logout");
        Assert.Equal(HttpStatusCode.OK, logoutGet.StatusCode);
        using var invalid = await PostAsync(client, Account + "Logout", [], token: null);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var stillSignedIn = await client.GetAsync("/Stock/Index");
        Assert.Equal(HttpStatusCode.OK, stillSignedIn.StatusCode);
        var logoutToken = Token(await logoutGet.Content.ReadAsStringAsync());
        using var logout = await PostAsync(client, Account + "Logout?returnUrl=%2F%2Foffsite.invalid", [], logoutToken);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal(Account + "Logout", logout.Headers.Location?.OriginalString);
        using var signedOut = await client.GetAsync("/Stock/Index");
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.Equal(Account + "Login", signedOut.Headers.Location?.AbsolutePath);
    }

    [Fact]
    public async Task PasswordFailures_UseExistingLockoutThreshold()
    {
        var (email, password) = await CreateUserAsync(Roles.Admin);
        using var scope = _host.Services.CreateScope();
        var threshold = scope.ServiceProvider.GetRequiredService<IOptions<IdentityOptions>>()
            .Value.Lockout.MaxFailedAccessAttempts;
        using var client = _host.CreateActorClient();
        var wrongPassword = NewPassword();
        for (var i = 0; i < threshold; i++)
        {
            using var response = await LoginAsync(client, email, wrongPassword);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True((await response.Content.ReadAsStringAsync()).Contains("Invalid login attempt.", StringComparison.Ordinal));
        }
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.IsLockedOutAsync((await users.FindByEmailAsync(email))!));
        using var validPassword = await LoginAsync(client, email, password);
        Assert.Equal(HttpStatusCode.OK, validPassword.StatusCode);
        using var protectedPage = await client.GetAsync("/Stock/Index");
        Assert.Equal(HttpStatusCode.Redirect, protectedPage.StatusCode);
    }

    [Fact]
    public async Task RegistrationConfirmation_DoesNotRevealAccountsOrLinks()
    {
        var (known, _) = await CreateUserAsync(Roles.Admin, confirmed: false);
        using var client = _host.CreateActorClient();
        foreach (var suffix in new[] { "", $"?email={Uri.EscapeDataString(known)}", "?email=missing%40example.invalid" })
        {
            using var response = await client.GetAsync(Account + "RegisterConfirmation" + suffix);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.True(html.Contains("If confirmation is available", StringComparison.Ordinal));
            Assert.False(html.Contains("confirm-link", StringComparison.Ordinal));
            Assert.False(html.Contains(known, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ConfirmationAndRecovery_ValidateTokensWithoutReturningThem()
    {
        var (email, password) = await CreateUserAsync(Roles.Admin, confirmed: false);
        using var adminClient = _host.CreateActorClient();
        using var blocked = await LoginAsync(adminClient, email, password);
        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);

        string id, confirmation, reset;
        using (var scope = _host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            id = user.Id;
            confirmation = Encode(await users.GenerateEmailConfirmationTokenAsync(user));
        }

        using var malformed = await adminClient.GetAsync(Account + $"ConfirmEmail?userId={id}&code=%21");
        Assert.Equal(HttpStatusCode.OK, malformed.StatusCode);
        Assert.True((await malformed.Content.ReadAsStringAsync()).Contains("Error confirming your email.", StringComparison.Ordinal));
        using var confirmed = await adminClient.GetAsync(Account + $"ConfirmEmail?userId={id}&code={confirmation}");
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var confirmationPage = await confirmed.Content.ReadAsStringAsync();
        Assert.True(confirmationPage.Contains("Thank you for confirming", StringComparison.Ordinal));
        Assert.False(confirmationPage.Contains(confirmation, StringComparison.Ordinal));

        using (var scope = _host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            reset = await users.GeneratePasswordResetTokenAsync((await users.FindByEmailAsync(email))!);
        }
        var resetPath = Account + "ResetPassword";
        using var malformedReset = await adminClient.GetAsync(resetPath + "?code=%21");
        Assert.Equal(HttpStatusCode.BadRequest, malformedReset.StatusCode);
        var resetFormToken = await GetTokenAsync(adminClient, resetPath + "?code=" + Encode(reset));
        var newPassword = NewPassword();
        using var changed = await PostAsync(adminClient, resetPath,
            [new("Input.Email", email), new("Input.Code", reset), new("Input.Password", newPassword),
             new("Input.ConfirmPassword", newPassword)], resetFormToken);
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        Assert.Equal(Account + "ResetPasswordConfirmation", changed.Headers.Location?.OriginalString);
        using var oldLogin = await LoginAsync(adminClient, email, password);
        Assert.Equal(HttpStatusCode.OK, oldLogin.StatusCode);
        using var newLogin = await LoginAsync(adminClient, email, newPassword);
        Assert.Equal(HttpStatusCode.Redirect, newLogin.StatusCode);
    }

    [Fact]
    public async Task RecoveryStampInvalidatesExistingSessionAfterValidationInterval()
    {
        var (email, password) = await CreateUserAsync(Roles.Admin);
        await using var validatingHost = await InventoryHttpFactory.CreateAsync(fixture, useTestIdentity: false,
            securityStampValidationInterval: TimeSpan.FromMilliseconds(100));
        using var client = validatingHost.CreateActorClient();
        using var login = await LoginAsync(client, email, password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        using var signedIn = await client.GetAsync("/Stock/Index");
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);

        using (var scope = validatingHost.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            Assert.True((await users.UpdateSecurityStampAsync(user)).Succeeded);
        }

        await Task.Delay(TimeSpan.FromMilliseconds(150));
        using var invalidated = await client.GetAsync("/Stock/Index");
        Assert.Equal(HttpStatusCode.Redirect, invalidated.StatusCode);
        Assert.Equal(Account + "Login", invalidated.Headers.Location?.AbsolutePath);
    }

    private async Task<(string Email, string Password)> CreateUserAsync(string role, bool confirmed = true)
    {
        using var scope = _host.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"{Guid.NewGuid():N}@example.invalid";
        var password = NewPassword();
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = confirmed };
        Assert.True((await manager.CreateAsync(user, password)).Succeeded, "Disposable user creation failed.");
        Assert.True((await manager.AddToRoleAsync(user, role)).Succeeded, "Disposable role assignment failed.");
        return (email, password);
    }

    private static string NewPassword() => "A9!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(18)).ToLowerInvariant();
    private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password, string? returnUrl = null)
    {
        var path = Account + "Login" + (returnUrl is null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl));
        var token = await GetTokenAsync(client, path);
        return await PostAsync(client, path, [new("Input.Email", email), new("Input.Password", password)], token);
    }

    private static async Task<string> GetTokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Token(await response.Content.ReadAsStringAsync());
    }

    private static string Token(string html)
    {
        var match = Regex.Match(html, """name="__RequestVerificationToken"[^>]+value="([^"]+)"[^>]*>""");
        Assert.True(match.Success, "The form did not emit an antiforgery token.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path,
        IEnumerable<KeyValuePair<string, string>> fields, string? token)
    {
        using var body = new FormUrlEncodedContent(token is null ? fields : fields.Append(new("__RequestVerificationToken", token)));
        return await client.PostAsync(path, body);
    }
}
