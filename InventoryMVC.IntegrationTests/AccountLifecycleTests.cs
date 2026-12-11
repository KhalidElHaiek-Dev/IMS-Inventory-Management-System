using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using InventoryMVC.Constants;
using InventoryMVC.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class AccountLifecycleTests(SqlServerTestFixture fixture)
    : IClassFixture<SqlServerTestFixture>, IAsyncLifetime
{
    private const string Account = "/Identity/Account/";
    private const string Accounts = "/Identity/Admin/Accounts";
    private InventoryHttpFactory _host = null!;

    public async Task InitializeAsync() => _host = await InventoryHttpFactory.CreateAsync(fixture, useTestIdentity: false);
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task PublicProvisioningAndRecoveryAreClosed()
    {
        using var client = _host.CreateActorClient();
        foreach (var path in new[] { Account + "Register", Account + "ForgotPassword" })
        {
            using var get = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        }

        var token = await TokenAsync(client, Account + "Login");
        using var register = await PostAsync(client, Account + "Register",
            [new("Input.Email", "public@example.invalid"), new("Input.Password", NewPassword()),
             new("Input.ConfirmPassword", NewPassword())], token);
        Assert.Equal(HttpStatusCode.NotFound, register.StatusCode);
        using var scope = _host.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>()
            .FindByEmailAsync("public@example.invalid"));
    }

    [Fact]
    public async Task AccountManagementRequiresAdministrator()
    {
        await using var authorizationHost = await InventoryHttpFactory.CreateAsync(fixture);
        using var anonymous = authorizationHost.CreateActorClient();
        using var challenged = await anonymous.GetAsync(Accounts);
        Assert.Equal(HttpStatusCode.Unauthorized, challenged.StatusCode);

        using var manager = authorizationHost.CreateActorClient(Roles.Manager);
        using var forbidden = await manager.GetAsync(Accounts);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var admin = authorizationHost.CreateActorClient(Roles.Admin);
        using var allowed = await admin.GetAsync(Accounts);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task AdministratorCanProvisionAccountAndIssueRecoveryLink()
    {
        var (adminEmail, adminPassword, _) = await CreateUserAsync(Roles.Admin);
        using var client = _host.CreateActorClient();
        using var login = await LoginAsync(client, adminEmail, adminPassword);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var email = $"{Guid.NewGuid():N}@example.invalid";
        var token = await TokenAsync(client, Accounts);
        using var created = await PostAsync(client, Accounts + "?handler=Create",
            [new("Create.Email", email), new("Create.Role", Roles.Manager)], token);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var html = await created.Content.ReadAsStringAsync();
        using var scope = _host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = Assert.IsType<ApplicationUser>(await users.FindByEmailAsync(email));
        Assert.True(user.EmailConfirmed);
        Assert.True(await users.IsInRoleAsync(user, Roles.Manager));
        Assert.Contains("Copy this one-time recovery link now.", html, StringComparison.Ordinal);
        Assert.Contains("/Identity/Account/ResetPassword", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdministratorCannotDemoteSelfOrAssignUnknownRole()
    {
        var (email, password, id) = await CreateUserAsync(Roles.Admin);
        using var client = _host.CreateActorClient();
        using var login = await LoginAsync(client, email, password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        var token = await TokenAsync(client, Accounts);

        using var selfDemotion = await PostAsync(client, Accounts + "?handler=Role",
            [new("userId", id), new("role", Roles.Manager)], token);
        Assert.Equal(HttpStatusCode.OK, selfDemotion.StatusCode);
        Assert.Contains("cannot remove your own administrator role",
            await selfDemotion.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        using var unknown = await PostAsync(client, Accounts + "?handler=Role",
            [new("userId", id), new("role", "SuperAdmin")], token);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using var scope = _host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.IsInRoleAsync((await users.FindByIdAsync(id))!, Roles.Admin));
    }

    [Fact]
    public async Task SoleAdministratorCannotDeleteAccountAndRetainsAccess()
    {
        await using var isolatedDatabase = new SqlServerTestFixture();
        await isolatedDatabase.InitializeAsync();
        await using var host = await InventoryHttpFactory.CreateAsync(isolatedDatabase, useTestIdentity: false);
        var (email, password, id) = await CreateUserAsync(Roles.Admin, host);
        using var client = host.CreateActorClient();
        using var login = await LoginAsync(client, email, password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        const string deletion = Account + "Manage/DeletePersonalData";
        using var get = await client.GetAsync(deletion);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        var token = await TokenAsync(client, Account + "Manage/PersonalData");
        using var post = await PostAsync(client, deletion, [new("Input.Password", password)], token);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);

        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Equal(id, Assert.Single(await users.GetUsersInRoleAsync(Roles.Admin)).Id);
        using var freshClient = host.CreateActorClient();
        using var freshLogin = await LoginAsync(freshClient, email, password);
        Assert.Equal(HttpStatusCode.Redirect, freshLogin.StatusCode);
        using var adminPage = await freshClient.GetAsync(Accounts);
        Assert.Equal(HttpStatusCode.OK, adminPage.StatusCode);
    }

    [Fact]
    public async Task LoginPostRateLimitIsIndependentOfAccountLockout()
    {
        await using var limitedHost = await InventoryHttpFactory.CreateAsync(fixture, useTestIdentity: false, loginPermitLimit: 2);
        using var client = limitedHost.CreateActorClient();
        var token = await TokenAsync(client, Account + "Login");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await PostAsync(client, Account + "Login",
                [new("Input.Email", $"missing{attempt}@example.invalid"), new("Input.Password", NewPassword())], token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var limited = await PostAsync(client, Account + "Login",
            [new("Input.Email", "another@example.invalid"), new("Input.Password", NewPassword())], token);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    private async Task<(string Email, string Password, string Id)> CreateUserAsync(
        string role, InventoryHttpFactory? host = null)
    {
        using var scope = (host ?? _host).Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"{Guid.NewGuid():N}@example.invalid";
        var password = NewPassword();
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        return (email, password, user.Id);
    }

    private static string NewPassword() => "A9!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(18)).ToLowerInvariant();

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password)
    {
        var token = await TokenAsync(client, Account + "Login");
        return await PostAsync(client, Account + "Login",
            [new("Input.Email", email), new("Input.Password", password)], token);
    }

    private static async Task<string> TokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var match = Regex.Match(await response.Content.ReadAsStringAsync(),
            """name="__RequestVerificationToken"[^>]+value="([^"]+)"[^>]*>""");
        Assert.True(match.Success);
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path,
        IEnumerable<KeyValuePair<string, string>> fields, string token)
    {
        using var body = new FormUrlEncodedContent(fields.Append(new("__RequestVerificationToken", token)));
        return await client.PostAsync(path, body);
    }
}
