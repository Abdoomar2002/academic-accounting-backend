using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcademyApi.Migrations
{
    /// <inheritdoc />
    public partial class AddCertificateFollowUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CertificateStatus",
                table: "Bookings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CertificateStatusNote",
                table: "Bookings",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CertificateStatusUpdatedAt",
                table: "Bookings",
                type: "datetimeoffset",
                nullable: true);

            // Existing certificate requests enter the new workflow as pending. Their original
            // creation time gives the follow-up page a meaningful initial timestamp, while rows
            // with no certificate keep a null timestamp until a request is actually created.
            migrationBuilder.Sql(
                """
                UPDATE [Bookings]
                SET [CertificateStatusUpdatedAt] = [CreatedAt]
                WHERE [WantsCert] = CAST(1 AS bit)
                   OR [CertificateTypeId] IS NOT NULL
                   OR NULLIF(LTRIM(RTRIM([CertName])), N'') IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CertificateStatus",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "CertificateStatusNote",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "CertificateStatusUpdatedAt",
                table: "Bookings");
        }
    }
}
