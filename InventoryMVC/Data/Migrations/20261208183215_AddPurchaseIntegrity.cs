using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryMVC.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPurchaseIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "CreationFingerprint",
                table: "Purchases",
                type: "binary(32)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CreationKey",
                table: "Purchases",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreationUserId",
                table: "Purchases",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Purchases",
                type: "rowversion",
                rowVersion: true,
                nullable: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Stocks_Quantity_Nonnegative",
                table: "Stocks",
                sql: "[Quantity] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_CreationUserId_CreationKey",
                table: "Purchases",
                columns: new[] { "CreationUserId", "CreationKey" },
                unique: true,
                filter: "[CreationUserId] IS NOT NULL AND [CreationKey] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Purchases_CreationRequest",
                table: "Purchases",
                sql: "([CreationUserId] IS NULL AND [CreationKey] IS NULL AND [CreationFingerprint] IS NULL) OR ([CreationUserId] IS NOT NULL AND [CreationKey] IS NOT NULL AND [CreationFingerprint] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Stocks_Quantity_Nonnegative",
                table: "Stocks");

            migrationBuilder.DropIndex(
                name: "IX_Purchases_CreationUserId_CreationKey",
                table: "Purchases");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Purchases_CreationRequest",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CreationFingerprint",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CreationKey",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "CreationUserId",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Purchases");
        }
    }
}
