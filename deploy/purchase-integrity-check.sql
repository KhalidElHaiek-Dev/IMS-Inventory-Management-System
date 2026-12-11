SET NOCOUNT ON;

DECLARE @phase nvarchar(10) = N'$(Phase)';
IF DB_NAME() <> N'$(ExpectedDatabase)' OR DB_ID() <= 4
    THROW 51035, 'Unexpected database. Check the connection target.', 1;
IF @phase NOT IN (N'pre', N'post')
    THROW 51035, 'Phase must be pre or post.', 1;

SELECT @@SERVERNAME AS [Server], DB_NAME() AS [Database], @phase AS [Phase];

IF OBJECT_ID(N'dbo.__EFMigrationsHistory', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Purchases', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Stocks', N'U') IS NULL
   OR COL_LENGTH(N'dbo.Sales', N'RowVersion') <> 8
   OR COL_LENGTH(N'dbo.Sales', N'RowVersion') IS NULL
   OR COL_LENGTH(N'dbo.Stocks', N'Quantity') IS NULL
    THROW 51035, 'Expected Exercise 32 baseline schema is missing.', 1;

SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;

DECLARE @known TABLE (Id nvarchar(150) PRIMARY KEY);
INSERT INTO @known VALUES (N'20261204161128_InitialCreate'), (N'20261208180051_AddSaleRowVersion');
IF @phase = N'post'
    INSERT INTO @known VALUES (N'20261208183215_AddPurchaseIntegrity');

SELECT Id AS MissingMigration FROM @known
EXCEPT SELECT MigrationId FROM dbo.__EFMigrationsHistory;
IF EXISTS (SELECT Id FROM @known EXCEPT SELECT MigrationId FROM dbo.__EFMigrationsHistory)
   OR EXISTS (SELECT MigrationId FROM dbo.__EFMigrationsHistory EXCEPT SELECT Id FROM @known)
    THROW 51035, 'Migration history differs from the expected history for this phase.', 1;

DECLARE @negative bigint = (SELECT COUNT_BIG(*) FROM dbo.Stocks WHERE Quantity < 0);
SELECT @negative AS NegativeStockRows;
IF @negative > 0
    THROW 51035, 'Negative stock exists, including any soft-deleted rows. Stop for approved reconciliation.', 1;

IF @phase = N'pre'
BEGIN
    IF COL_LENGTH(N'dbo.Purchases', N'CreationKey') IS NOT NULL
       OR COL_LENGTH(N'dbo.Purchases', N'CreationUserId') IS NOT NULL
       OR COL_LENGTH(N'dbo.Purchases', N'CreationFingerprint') IS NOT NULL
       OR COL_LENGTH(N'dbo.Purchases', N'RowVersion') IS NOT NULL
       OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE name IN
          (N'CK_Stocks_Quantity_Nonnegative', N'CK_Purchases_CreationRequest'))
       OR EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Purchases')
          AND name = N'IX_Purchases_CreationUserId_CreationKey')
        THROW 51035, 'Unexpected Exercise 34 schema objects. Investigate schema drift.', 1;

    SELECT COUNT_BIG(*) AS PurchasesWithoutCreationKey FROM dbo.Purchases;
    SELECT N'20261208183215_AddPurchaseIntegrity' AS ExpectedPendingMigration, N'PASS' AS Result;
    RETURN;
END;

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Purchases')
    AND name = N'RowVersion' AND system_type_id = TYPE_ID(N'timestamp') AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Purchases')
    AND name = N'CreationKey' AND system_type_id = TYPE_ID(N'uniqueidentifier') AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Purchases')
    AND name = N'CreationUserId' AND system_type_id = TYPE_ID(N'nvarchar') AND max_length = 256 AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Purchases')
    AND name = N'CreationFingerprint' AND system_type_id = TYPE_ID(N'binary') AND max_length = 32 AND is_nullable = 1)
    THROW 51035, 'Purchase integrity columns are missing or incompatible.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.Stocks') AND name = N'CK_Stocks_Quantity_Nonnegative'
    AND is_not_trusted = 0 AND is_disabled = 0 AND is_not_for_replication = 0
    AND REPLACE(REPLACE(REPLACE(definition, N'(', N''), N')', N''), N' ', N'') = N'[Quantity]>=0')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.Purchases') AND name = N'CK_Purchases_CreationRequest'
    AND is_not_trusted = 0 AND is_disabled = 0 AND is_not_for_replication = 0)
    THROW 51035, 'A required constraint is missing, disabled, or untrusted.', 1;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes AS i
    WHERE i.object_id = OBJECT_ID(N'dbo.Purchases') AND i.name = N'IX_Purchases_CreationUserId_CreationKey'
      AND i.is_unique = 1 AND i.is_disabled = 0 AND i.ignore_dup_key = 0 AND i.has_filter = 1
      AND REPLACE(REPLACE(REPLACE(i.filter_definition, N'(', N''), N')', N''), N' ', N'')
          = N'[CreationUserId]ISNOTNULLAND[CreationKey]ISNOTNULL'
      AND (SELECT COUNT(*) FROM sys.index_columns AS c
           WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal > 0) = 2
      AND EXISTS (SELECT 1 FROM sys.index_columns AS c WHERE c.object_id = i.object_id
                  AND c.index_id = i.index_id AND c.key_ordinal = 1
                  AND COL_NAME(c.object_id, c.column_id) = N'CreationUserId')
      AND EXISTS (SELECT 1 FROM sys.index_columns AS c WHERE c.object_id = i.object_id
                  AND c.index_id = i.index_id AND c.key_ordinal = 2
                  AND COL_NAME(c.object_id, c.column_id) = N'CreationKey'))
    THROW 51035, 'Expected filtered unique purchase key index is missing or incompatible.', 1;

EXEC sys.sp_executesql N'SELECT COUNT_BIG(*) AS PurchasesWithoutCreationKey FROM dbo.Purchases WHERE CreationKey IS NULL;';
SELECT N'PASS' AS Result;
