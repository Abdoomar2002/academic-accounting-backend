using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcademyApi.Migrations
{
    /// <inheritdoc />
    public partial class AddCommissionSettlements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CommissionSettlementId",
                table: "Bookings",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CommissionSettlements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    BusinessDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ByName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TotalAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BookingCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommissionSettlements", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommissionPayouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SettlementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BookingCount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommissionPayouts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CommissionPayouts_CommissionSettlements_SettlementId",
                        column: x => x.SettlementId,
                        principalTable: "CommissionSettlements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CommissionSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SettlementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TransferMethodId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    MethodName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BalanceBefore = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommissionSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CommissionSources_CommissionSettlements_SettlementId",
                        column: x => x.SettlementId,
                        principalTable: "CommissionSettlements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_CommissionSettlementId",
                table: "Bookings",
                column: "CommissionSettlementId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionPayouts_SettlementId",
                table: "CommissionPayouts",
                column: "SettlementId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionSettlements_CreatedAt",
                table: "CommissionSettlements",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionSources_SettlementId",
                table: "CommissionSources",
                column: "SettlementId");

            migrationBuilder.AddForeignKey(
                name: "FK_Bookings_CommissionSettlements_CommissionSettlementId",
                table: "Bookings",
                column: "CommissionSettlementId",
                principalTable: "CommissionSettlements",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Bookings_CommissionSettlements_CommissionSettlementId",
                table: "Bookings");

            migrationBuilder.DropTable(
                name: "CommissionPayouts");

            migrationBuilder.DropTable(
                name: "CommissionSources");

            migrationBuilder.DropTable(
                name: "CommissionSettlements");

            migrationBuilder.DropIndex(
                name: "IX_Bookings_CommissionSettlementId",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "CommissionSettlementId",
                table: "Bookings");
        }
    }
}
