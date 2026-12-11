using System.Security.Claims;
using System.Text.Encodings.Web;
using InventoryMVC.Constants;
using InventoryMVC.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace InventoryMVC.IntegrationTests;

internal sealed class InventoryHttpFactory(string connectionString, bool useTestIdentity, int loginPermitLimit,
    TimeSpan? securityStampValidationInterval) : WebApplicationFactory<Program>
{
    public static async Task<InventoryHttpFactory> CreateAsync(
        SqlServerTestFixture fixture, bool useTestIdentity = true, int loginPermitLimit = 100,
        TimeSpan? securityStampValidationInterval = null)
    {
        await using var context = fixture.CreateDbContext();
        var connection = context.Database.GetDbConnection();
        if (!connection.Database.StartsWith("InventoryMVC_Test_", StringComparison.Ordinal))
            throw new InvalidOperationException("The HTTP host requires a disposable database.");

        // SqlClient hides the password after the connection has been opened.
        var unopenedConnectionString = connection.ConnectionString;

        foreach (var role in Roles.GetAll)
        {
            var normalized = role.ToUpperInvariant();
            if (!await context.Roles.AnyAsync(r => r.NormalizedName == normalized))
                context.Roles.Add(new IdentityRole(role) { NormalizedName = normalized });
        }
        await context.SaveChangesAsync();
        return new InventoryHttpFactory(unopenedConnectionString, useTestIdentity, loginPermitLimit,
            securityStampValidationInterval);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Host configuration is available before Program reads its connection string.
        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString,
            ["AdminBootstrap:Enabled"] = "false",
            ["LoginRateLimit:PermitLimit"] = loginPermitLimit.ToString(),
            ["LoginRateLimit:WindowSeconds"] = "60"
        }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            // Override the runtime options too, regardless of machine configuration.
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.AddScoped(_ => new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer(connectionString).Options);
            if (securityStampValidationInterval is TimeSpan interval)
                services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = interval);
            if (!useTestIdentity)
                return;
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = "TestIdentity";
                options.DefaultChallengeScheme = "TestIdentity";
                options.DefaultForbidScheme = "TestIdentity";
            }).AddScheme<AuthenticationSchemeOptions, TestIdentityHandler>("TestIdentity", _ => { });
        });
    }

    public HttpClient CreateActorClient(string? role = null)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        if (role is not null)
            client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private sealed class TestIdentityHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Role", out var header))
                return Task.FromResult(AuthenticateResult.NoResult());

            var role = header.ToString();
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, role), new Claim(ClaimTypes.Role, role)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
