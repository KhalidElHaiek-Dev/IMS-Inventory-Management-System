# Inventory Management System

[![Verify Inventory Management System](https://github.com/KhalidElHaiek-Dev/inventory-management-system/actions/workflows/verify.yml/badge.svg?branch=main)](https://github.com/KhalidElHaiek-Dev/inventory-management-system/actions/workflows/verify.yml)

An ASP.NET Core MVC inventory app backed by SQL Server and EF Core. It handles
products, categories, suppliers, purchases, sales, and stock, with ASP.NET Core
Identity for authentication and roles.

![Inventory dashboard showing weekly inventory movement](docs/screenshots/dashboard.png)

The dashboard reports current stock, units purchased and sold over seven UTC
dates, and recent transactions. Its chart has a tabular equivalent. Catalog
and transaction registers keep every field available on phones, with horizontal
scrolling for wide tables. [Mobile dashboard](docs/screenshots/dashboard-mobile.png)
and [purchase register](docs/screenshots/purchases.png) show the same workspace
with fictional data.

## Architecture

MVC controllers handle inventory requests and render Razor views. ASP.NET Core
Identity manages accounts, roles, and authentication cookies. EF Core maps the
catalog and transaction records to SQL Server, which enforces stock constraints
and stores concurrency tokens. The xUnit suite exercises the HTTP pipeline,
database migrations, and stock transactions against disposable SQL Server
databases. Hosted CI runs a one-test SQL authentication preflight before the
full 84-test gate.

## Demo walkthrough

Sign in as an administrator. Create a category, supplier, and product. Record a
purchase of 10 units, then a sale of 3 units. The stock page should show 7 units
available. A sale of 8 units should be rejected with the balance still at 7.

Stock and transaction records change together. SQL Server enforces a
nonnegative stock balance, purchase and sale edits detect stale versions, and
retried purchase submissions use a persisted request key to avoid a duplicate
stock credit.

## Integration tests

Set `INVENTORYMVC_TEST_SQLSERVER` to a connection targeting `master` on a
dedicated SQL Server test instance. The test login needs permission to create
and drop the generated `InventoryMVC_Test_*` databases. The fixture applies
migrations to those databases and cleans them up after the run.

```powershell
dotnet test .\InventoryMVC\InventoryMVC.slnx -c Release
```

The [verification workflow](.github/workflows/verify.yml) provisions a fresh
loopback SQL Server container for each hosted run. It generates a temporary
database password for the job and removes the container during cleanup.

## Local development

Requirements: PowerShell 7 for the commands below, a currently serviced .NET 10 SDK and ASP.NET Core runtime
(10.0.405 SDK / 10.0.16 runtime or later), SQL Server, and EF Core CLI tooling
compatible with the project's EF Core version. Keep the deployment host on the
latest .NET 10 patch; updating the SDK alone does not update a
framework-dependent host runtime.

```powershell
dotnet tool install dotnet-ef --version 10.0.16 --tool-path ./.review-tools
dotnet restore .\InventoryMVC\InventoryMVC.csproj
dotnet build .\InventoryMVC\InventoryMVC.csproj --no-restore
```

1. Create a dedicated local development database. Supply its connection under
   `ConnectionStrings:DefaultConnection` through the project's User Secrets
   store in Development. Verify the effective server, database, and login before
   using it. Environment variables can override User Secrets.
2. Apply the checked-in migrations with a provisioning identity targeting that
   database. Provision the Identity roles `Admin`, `Manager`, and `Account`.
   Startup stops if migrations are pending or a required role is missing.
3. Run under an identity scoped to the development database. Use a loopback
   launch profile for local development.

The design-time factory uses an offline placeholder. Pass the disposable or
development database explicitly when applying migrations:

```powershell
$provisioningConnection = Read-Host 'Connection string for the dedicated development database' -MaskInput
& ./.review-tools/dotnet-ef database update --project ./InventoryMVC/InventoryMVC.csproj --connection $provisioningConnection
Remove-Variable provisioningConnection
```

After confirming the target, run the following with a provisioning identity in
that database. Enable quoted identifiers in your SQL client (use `sqlcmd -I`
when using the command-line client).

```sql
SET QUOTED_IDENTIFIER ON;
INSERT INTO AspNetRoles (Id, Name, NormalizedName)
SELECT CONVERT(nvarchar(36), NEWID()), role.Name, UPPER(role.Name)
FROM (VALUES (N'Admin'), (N'Manager'), (N'Account')) AS role(Name)
WHERE NOT EXISTS (
    SELECT 1 FROM AspNetRoles AS existing
    WHERE existing.NormalizedName = UPPER(role.Name)
);
```

Administrator bootstrap is disabled by default. To create the first administrator
in a fresh development database, supply `AdminBootstrap:Email` and
`AdminBootstrap:Password` privately and enable `AdminBootstrap:Enabled` for
that run only. The initializer requires Development and an empty user table.
Clear all three overrides afterward. Keep connection values and passwords out
of commits, shell history, and logs.

In PowerShell, set the following process-scoped overrides for the first launch.
Use an administrator email and password you control.

```powershell
dotnet dev-certs https --trust
$env:ConnectionStrings__DefaultConnection = Read-Host 'Development runtime connection string' -MaskInput
$env:AdminBootstrap__Email = Read-Host 'Initial administrator email'
$env:AdminBootstrap__Password = Read-Host 'Initial administrator password' -MaskInput
$env:AdminBootstrap__Enabled = 'true'
try {
    dotnet run --project ./InventoryMVC/InventoryMVC.csproj --launch-profile https
} finally {
    Remove-Item Env:AdminBootstrap__Enabled, Env:AdminBootstrap__Email, Env:AdminBootstrap__Password
    Remove-Item Env:ConnectionStrings__DefaultConnection
}
```

Open https://localhost:7239 and sign in. For later launches, configure the
runtime connection through User Secrets or the process environment and leave
bootstrap disabled. The Identity application cookie is
Secure, HttpOnly, and SameSite=Lax. The confirmation page does not publish
tokens. Confirmation and password recovery delivery require a configured email
sender. No external sender is included in this setup.

## Account lifecycle

Managed accounts can download their personal data. Account self-deletion is
disabled, including direct requests to the former Identity deletion page.

Public registration and public forgot-password requests are disabled. An
administrator provisions accounts and assigns one of the existing `Admin`,
`Manager`, or `Account` roles from **Administration > Accounts**. The page
creates a confirmed account with a random initial password and shows a
time-limited Identity password-reset link once. Transfer that bearer link to the
intended user through a secure out-of-band channel and only over HTTPS. Issuing
another recovery link rotates the security stamp. Older reset links are rejected
and existing sessions are rejected when Identity next validates their security
stamp. A session can remain usable until that validation occurs.
Configure an email sender and redesign delivery before enabling public recovery;
none is required for this portfolio deployment.

Role changes require `Admin`. An administrator cannot remove their own Admin
role, and serialized role updates preserve at least one administrator. The
Development-only empty-database bootstrap remains the recovery path when
initially provisioning a new database, not a routine account-management path.

Login POSTs have an in-process, fixed-window limit partitioned by client IP in
addition to Identity's per-account lockout. Defaults are 10 attempts per 60
seconds and can be tuned with `LoginRateLimit:PermitLimit` and
`LoginRateLimit:WindowSeconds`. This intentionally assumes one application
instance; use a shared limiter at the reverse proxy or gateway before scaling
out. Users behind the same NAT can share a quota.

## Limitations

This portfolio application requires SQL Server and an administrator-managed
account. It has no public registration, email delivery, or distributed rate
limiting. The integration suite covers selected HTTP flows, stock integrity,
and migrations. It has limited automated browser and responsive-layout coverage.

See [third-party notices](THIRD-PARTY-NOTICES.md) for licenses and attribution.

## Purchase integrity rollout

Use the read-only check with a SQL login that can read migration history,
purchases, stock and schema metadata. From the repository root, substitute the
intended server and database in both places. SQLCMD variables are for trusted
operator-supplied values. `-b` makes a failed check exit nonzero.

```powershell
sqlcmd -S SERVER -d DATABASE -E -b -v Phase=pre ExpectedDatabase=DATABASE -i .\deploy\purchase-integrity-check.sql
```

1. Drain writes and stop the old app. Back up the target and confirm a restore
   path. Run the preflight against the quiesced target and verify the reported
   server, database, migration history and counts. The supported starting point
   is Exercise 32's schema. Purchase rows without keys are expected, including
   soft-deleted rows. Keep their null keys. Any negative stock blocks rollout and
   requires separately approved reconciliation.
2. With a provisioning identity, apply the reviewed EF migration from
   `AddSaleRowVersion` to `AddPurchaseIntegrity` to the explicitly verified target.
   Keep one migration runner. The new app requires the new schema. Old writers
   can bypass purchase idempotency and can hit the new stock constraint, so keep
   versions from serving writes concurrently.
3. Run the same command with `Phase=post`. It requires the complete migration
   history, expected columns and filtered index, and trusted enabled constraints.
   Compare the keyless count with preflight before restoring traffic. Start the
   new app under its restricted identity, confirm startup and open fresh
   purchase forms. Old create forms lack keys and old edit forms lack rowversions.
   Reopen them. If a previous submission's outcome is unclear, check purchase
   history before submitting a fresh form.
4. On failure, keep writes paused. Review the SQL error and rerun the relevant
   checks. If pre passes, the baseline is intact and the migration can be retried
   after addressing the cause. If post passes after a connection failure, the
   migration committed. If neither passes, investigate drift before proceeding.
   For rollback after schema commit, use the verified recovery plan. Restoring a
   backup after writes resume requires explicit data-loss review, and the down
   migration removes durable replay receipts.
