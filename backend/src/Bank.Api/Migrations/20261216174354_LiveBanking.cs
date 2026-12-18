using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bank.Api.Migrations
{
    /// <inheritdoc />
    public partial class LiveBanking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_LedgerEntries_Type",
                table: "LedgerEntries");

            migrationBuilder.AddColumn<decimal>(
                name: "TdsDeducted",
                table: "Deposits",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DateOfBirth",
                table: "Customers",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "OpenedOn",
                table: "Customers",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Pan",
                table: "Customers",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TdsDeclarationFy",
                table: "Customers",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NextCustomerNumber",
                table: "BankSettings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "TdsRecords",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CustomerId = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    FinancialYear = table.Column<int>(type: "int", nullable: false),
                    DepositId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Interest = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Rate = table.Column<decimal>(type: "decimal(9,6)", precision: 18, scale: 2, nullable: false),
                    Tds = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Basis = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TdsRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TdsRecords_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TdsRecords_Deposits_DepositId",
                        column: x => x.DepositId,
                        principalTable: "Deposits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_LedgerEntries_Type",
                table: "LedgerEntries",
                sql: "[EntryType] IN ('activity','cash_deposit','cash_withdrawal','fd_booking','fd_maturity','fd_premature','savings_interest','tds')");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_Pan",
                table: "Customers",
                column: "Pan",
                unique: true,
                filter: "[Pan] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TdsRecords_CustomerId_FinancialYear",
                table: "TdsRecords",
                columns: new[] { "CustomerId", "FinancialYear" });

            migrationBuilder.CreateIndex(
                name: "IX_TdsRecords_DepositId",
                table: "TdsRecords",
                column: "DepositId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TdsRecords");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LedgerEntries_Type",
                table: "LedgerEntries");

            migrationBuilder.DropIndex(
                name: "IX_Customers_Pan",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "TdsDeducted",
                table: "Deposits");

            migrationBuilder.DropColumn(
                name: "DateOfBirth",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "OpenedOn",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "Pan",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "TdsDeclarationFy",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "NextCustomerNumber",
                table: "BankSettings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LedgerEntries_Type",
                table: "LedgerEntries",
                sql: "[EntryType] IN ('activity','cash_deposit','cash_withdrawal','fd_booking','fd_maturity','fd_premature','savings_interest')");
        }
    }
}
