using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcademyApi.Migrations
{
    /// <inheritdoc />
    public partial class AddCertificatePaymentLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CertificatePaymentId",
                table: "Bookings",
                type: "uniqueidentifier",
                nullable: true);

            // Link certificate receipts created before the explicit id was introduced. The note
            // prefix and enrollment date distinguish these from ordinary course installments; use
            // the newest match in the unlikely event that legacy data contains duplicates.
            migrationBuilder.Sql("""
                UPDATE [b]
                SET [b].[CertificatePaymentId] = [certificatePayment].[Id]
                FROM [Bookings] AS [b]
                CROSS APPLY (
                    SELECT TOP(1) [p].[Id]
                    FROM [InstallmentPayments] AS [p]
                    WHERE [p].[BookingId] = [b].[Id]
                      AND [p].[PaidOn] = [b].[CertEnrolledOn]
                      AND [p].[Note] LIKE N'رسوم شهادة دولية:%'
                    ORDER BY [p].[CreatedAt] DESC
                ) AS [certificatePayment]
                WHERE [b].[CertEnrolledOn] IS NOT NULL
                  AND [b].[CertificatePaymentId] IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CertificatePaymentId",
                table: "Bookings");
        }
    }
}
