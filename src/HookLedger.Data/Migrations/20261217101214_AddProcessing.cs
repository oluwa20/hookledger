using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HookLedger.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "ReceivedWebhooks",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LastError",
                table: "ReceivedWebhooks",
                type: "nvarchar(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextAttemptAt",
                table: "ReceivedWebhooks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentRef",
                table: "ReceivedWebhooks",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessedAt",
                table: "ReceivedWebhooks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "ReceivedWebhooks",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                // Events stored before block 3 still need processing.
                defaultValue: "Pending");

            migrationBuilder.CreateTable(
                name: "Payments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PaymentRef = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    RefundedMinor = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                    CustomerRef = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    LastEventAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payments", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReceivedWebhooks_Provider_PaymentRef_Status",
                table: "ReceivedWebhooks",
                columns: new[] { "Provider", "PaymentRef", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ReceivedWebhooks_Status_NextAttemptAt",
                table: "ReceivedWebhooks",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_Provider_PaymentRef",
                table: "Payments",
                columns: new[] { "Provider", "PaymentRef" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_ReceivedWebhooks_Provider_PaymentRef_Status",
                table: "ReceivedWebhooks");

            migrationBuilder.DropIndex(
                name: "IX_ReceivedWebhooks_Status_NextAttemptAt",
                table: "ReceivedWebhooks");

            migrationBuilder.DropColumn(
                name: "Attempts",
                table: "ReceivedWebhooks");

            migrationBuilder.DropColumn(
                name: "LastError",
                table: "ReceivedWebhooks");

            migrationBuilder.DropColumn(
                name: "NextAttemptAt",
                table: "ReceivedWebhooks");

            migrationBuilder.DropColumn(
                name: "PaymentRef",
                table: "ReceivedWebhooks");

            migrationBuilder.DropColumn(
                name: "ProcessedAt",
                table: "ReceivedWebhooks");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "ReceivedWebhooks");
        }
    }
}
