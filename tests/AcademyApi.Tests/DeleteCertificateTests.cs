using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Financials;
using AcademyApi.Features.Trainees;
using AcademyApi.Infrastructure.Persistence;
using AcademyApi.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AcademyApi.Tests;

public class DeleteCertificateTests : IntegrationTestBase
{
    private static async Task<CertificateTypeDto> CertificateAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<CertificateTypeDto>>("/api/certificate-types"))!.First();

    private static async Task<TraineeDto> RegisterAsync(HttpClient client, Guid methodId,
        decimal total, decimal paid, CertificateTypeDto? certificate = null, string phone = "01000004101")
    {
        var courseId = await client.FirstCourseIdAsync();
        var remaining = total - paid;
        var response = await client.RegisterTraineeAsync(
            courseId,
            null,
            total,
            paid,
            due: remaining > 0 ? DateOnly.FromDateTime(DateTime.Today.AddDays(30)).ToString("yyyy-MM-dd") : null,
            phone: phone,
            transferMethodId: methodId,
            certificateTypeId: certificate?.Id,
            certFee: certificate?.FeeEgp ?? 0m);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    private static async Task<TraineeDto> TraineeAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!.Single(t => t.Id == id);

    private static async Task<MethodReconciliationDto> ClosingLineAsync(
        HttpClient client, DateOnly day, string methodName) =>
        (await client.GetFromJsonAsync<DailyClosingDto>(
            $"/api/financials/daily-closing?date={day:yyyy-MM-dd}"))!.Lines.Single(l => l.Method == methodName);

    [Fact]
    public async Task Deleting_a_registration_certificate_removes_its_row_and_reverses_only_its_fee()
    {
        var admin = await ClientAsAsync("admin");
        var manager = await ClientAsAsync("manager");
        var certificate = await CertificateAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var fee = certificate.FeeEgp;
        var trainee = await RegisterAsync(admin, method.Id, 5000m + fee, 5000m + fee,
            certificate, "01000004111");
        var day = DateOnly.FromDateTime(DateTime.Today);
        var before = await ClosingLineAsync(admin, day, method.Name);

        var response = await manager.DeleteAsync($"/api/trainees/{trainee.Id}/certificate");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var after = await TraineeAsync(admin, trainee.Id);
        Assert.False(after.WantsCert);
        Assert.Null(after.CertificateTypeId);
        Assert.Null(after.CertName);
        Assert.Null(after.CertEnrolledOn);
        Assert.Equal(0m, after.CertFee);
        Assert.Equal(5000m, after.TotalPrice);
        Assert.Equal(5000m, after.OriginalPrice);
        Assert.Equal(5000m, after.PaidAmount);
        Assert.Equal(0m, after.Remaining);
        Assert.Equal("Full", after.PayType);

        var closing = await ClosingLineAsync(admin, day, method.Name);
        Assert.Equal(before.IncomingBookings - fee, closing.IncomingBookings);
        Assert.Equal(before.IncomingInstallments, closing.IncomingInstallments);
        Assert.DoesNotContain(
            (await admin.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!,
            row => row.Id == trainee.Id);

        using var auditScope = Factory.Services.CreateScope();
        var auditDb = auditScope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        Assert.Contains(await auditDb.AuditLogs.ToListAsync(), row =>
            row.Path == $"/api/trainees/{trainee.Id}/certificate"
            && row.Action == "delete-certificate"
            && row.StatusCode == 204);
    }

    [Fact]
    public async Task Deleting_a_later_certificate_removes_its_exact_receipt_but_keeps_course_installments()
    {
        var admin = await ClientAsAsync("admin");
        var certificate = await CertificateAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var trainee = await RegisterAsync(admin, method.Id, 5000m, 4000m,
            phone: "01000004121");

        var coursePaymentResponse = await admin.PostAsJsonAsync("/api/installments", new
        {
            bookingId = trainee.Id,
            traineeName = trainee.Name,
            phone = trainee.Phone1,
            courseName = trainee.CourseName,
            transferMethodId = method.Id,
            amount = 250m,
            note = "قسط دورة عادي",
        });
        coursePaymentResponse.EnsureSuccessStatusCode();

        var addResponse = await admin.PostAsJsonAsync($"/api/trainees/{trainee.Id}/certificate", new
        {
            certificateTypeId = certificate.Id,
            amount = 350m,
            transferMethodId = method.Id,
            note = "دفعة الشهادة",
        });
        addResponse.EnsureSuccessStatusCode();

        Guid coursePaymentId;
        Guid certificatePaymentId;
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            var booking = await db.Bookings.SingleAsync(b => b.Id == trainee.Id);
            var payments = await db.InstallmentPayments.Where(p => p.BookingId == trainee.Id).ToListAsync();
            coursePaymentId = payments.Single(p => p.Note == "قسط دورة عادي").Id;
            certificatePaymentId = payments.Single(p => p.Note!.StartsWith("رسوم شهادة دولية:")).Id;
            Assert.Equal(certificatePaymentId, booking.CertificatePaymentId);
        }

        var before = await ClosingLineAsync(admin, DateOnly.FromDateTime(DateTime.Today), method.Name);
        (await admin.DeleteAsync($"/api/trainees/{trainee.Id}/certificate")).EnsureSuccessStatusCode();

        var after = await TraineeAsync(admin, trainee.Id);
        Assert.Equal(5000m, after.TotalPrice);
        Assert.Equal(4250m, after.PaidAmount);
        Assert.Equal(750m, after.Remaining);
        Assert.Equal("Installment", after.PayType);

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            var remainingPayment = Assert.Single(await db.InstallmentPayments
                .Where(p => p.BookingId == trainee.Id).ToListAsync());
            Assert.Equal(coursePaymentId, remainingPayment.Id);
            Assert.NotEqual(certificatePaymentId, remainingPayment.Id);
        }

        var closing = await ClosingLineAsync(admin, DateOnly.FromDateTime(DateTime.Today), method.Name);
        Assert.Equal(before.IncomingBookings, closing.IncomingBookings);
        Assert.Equal(before.IncomingInstallments - 350m, closing.IncomingInstallments);
    }

    [Fact]
    public async Task Deleting_after_the_certificate_receipt_was_already_deleted_does_not_reduce_paid_twice()
    {
        var admin = await ClientAsAsync("admin");
        var certificate = await CertificateAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var trainee = await RegisterAsync(admin, method.Id, 5000m, 5000m,
            phone: "01000004131");

        (await admin.PostAsJsonAsync($"/api/trainees/{trainee.Id}/certificate", new
        {
            certificateTypeId = certificate.Id,
            amount = 350m,
            transferMethodId = method.Id,
        })).EnsureSuccessStatusCode();

        Guid certificatePaymentId;
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            certificatePaymentId = (await db.Bookings.SingleAsync(b => b.Id == trainee.Id)).CertificatePaymentId!.Value;
        }

        (await admin.DeleteAsync($"/api/installments/{certificatePaymentId}")).EnsureSuccessStatusCode();
        var afterReceiptDeletion = await TraineeAsync(admin, trainee.Id);
        Assert.Equal(5350m, afterReceiptDeletion.TotalPrice);
        Assert.Equal(5000m, afterReceiptDeletion.PaidAmount);

        (await admin.DeleteAsync($"/api/trainees/{trainee.Id}/certificate")).EnsureSuccessStatusCode();

        var afterCertificateDeletion = await TraineeAsync(admin, trainee.Id);
        Assert.Equal(5000m, afterCertificateDeletion.TotalPrice);
        Assert.Equal(5000m, afterCertificateDeletion.PaidAmount);
        Assert.Equal(0m, afterCertificateDeletion.Remaining);
        Assert.Equal("Full", afterCertificateDeletion.PayType);
    }

    [Fact]
    public async Task Cancelling_a_certificate_remains_metadata_only_and_keeps_the_row_and_accounting()
    {
        var admin = await ClientAsAsync("admin");
        var manager = await ClientAsAsync("manager");
        var certificate = await CertificateAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var trainee = await RegisterAsync(admin, method.Id, 5000m, 5000m,
            phone: "01000004141");
        (await admin.PostAsJsonAsync($"/api/trainees/{trainee.Id}/certificate", new
        {
            certificateTypeId = certificate.Id,
            amount = 350m,
            transferMethodId = method.Id,
        })).EnsureSuccessStatusCode();

        var day = DateOnly.FromDateTime(DateTime.Today);
        var closingBefore = await ClosingLineAsync(admin, day, method.Name);

        var cancel = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}/certificate-status", new
        {
            status = "Cancelled",
            note = "ألغيت المتابعة فقط",
        });
        cancel.EnsureSuccessStatusCode();

        var after = await TraineeAsync(admin, trainee.Id);
        Assert.Equal("Cancelled", after.CertificateStatus);
        Assert.True(after.WantsCert);
        Assert.Equal(5350m, after.TotalPrice);
        Assert.Equal(5350m, after.PaidAmount);
        Assert.Contains(
            (await admin.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!,
            row => row.Id == trainee.Id && row.CertificateStatus == "Cancelled");

        var closingAfter = await ClosingLineAsync(admin, day, method.Name);
        Assert.Equal(closingBefore.TotalIncoming, closingAfter.TotalIncoming);
        Assert.Equal(closingBefore.IncomingInstallments, closingAfter.IncomingInstallments);

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        Assert.Single(await db.InstallmentPayments.Where(p => p.BookingId == trainee.Id).ToListAsync());
    }

    [Theory]
    [InlineData("admin", HttpStatusCode.NoContent)]
    [InlineData("ceo", HttpStatusCode.NoContent)]
    [InlineData("manager", HttpStatusCode.NoContent)]
    [InlineData("cs", HttpStatusCode.Forbidden)]
    [InlineData("marketing", HttpStatusCode.Forbidden)]
    public async Task Certificate_deletion_is_limited_to_managers(string role, HttpStatusCode expected)
    {
        var admin = await ClientAsAsync("admin");
        var certificate = await CertificateAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var trainee = await RegisterAsync(admin, method.Id, 5000m + certificate.FeeEgp,
            5000m + certificate.FeeEgp, certificate, $"010000042{role.Length:00}");

        var actor = await ClientAsAsync(role);
        var response = await actor.DeleteAsync($"/api/trainees/{trainee.Id}/certificate");

        Assert.Equal(expected, response.StatusCode);
    }
}
