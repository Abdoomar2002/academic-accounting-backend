using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Commissions;
using AcademyApi.Features.Financials;
using AcademyApi.Features.Trainees;
using AcademyApi.Infrastructure.Persistence;
using AcademyApi.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// A trainee who skipped the international certificate at registration can be enrolled later.
/// Two rules make this more than a field edit:
///  • the fee is whatever was actually collected (498 or 502 for a "500" certificate is settled,
///    never a remainder and never a credit), and
///  • the money arrives on the enrollment day, so it belongs in THAT day's closing — not in the
///    closing of the day the trainee originally registered.
/// </summary>
public class AddCertificateLaterTests : IntegrationTestBase
{
    private static async Task<CertificateTypeDto> CertAsync(HttpClient c)
        => (await c.GetFromJsonAsync<List<CertificateTypeDto>>("/api/certificate-types"))!.First();

    /// <summary>Registers a trainee with no certificate and returns the booking.</summary>
    private static async Task<TraineeDto> RegisterPlainAsync(HttpClient c, decimal total = 5000, decimal paid = 5000,
        Guid? methodId = null, string phone = "01000002001")
    {
        var course = await c.FirstCourseIdAsync();
        var res = await c.RegisterTraineeAsync(course, null, total, paid, transferMethodId: methodId, phone: phone);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    /// <summary>Back-dates a booking so "registration day" and "today" are genuinely different days.</summary>
    private async Task BackdateAsync(Guid bookingId, DateOnly day)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        var b = await db.Bookings.FirstAsync(x => x.Id == bookingId);
        b.BusinessDate = day;
        await db.SaveChangesAsync();
    }

    private static Task<HttpResponseMessage> AddCertAsync(HttpClient c, Guid bookingId, Guid certId,
        decimal amount, Guid? methodId, string? note = null)
        => c.PostAsJsonAsync($"/api/trainees/{bookingId}/certificate",
            new { certificateTypeId = certId, amount, transferMethodId = methodId, note });

    // ─────────────────────────── the core case ───────────────────────────

    [Fact]
    public async Task A_trainee_without_a_certificate_can_enroll_in_one_later()
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var t = await RegisterPlainAsync(admin, methodId: method.Id);
        Assert.False(t.WantsCert);
        Assert.Null(t.CertificateTypeId);

        var res = await AddCertAsync(admin, t.Id, cert.Id, 350m, method.Id);
        res.EnsureSuccessStatusCode();
        var after = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;

        Assert.True(after.WantsCert);
        Assert.Equal(cert.Id, after.CertificateTypeId);
        Assert.Equal(cert.Name, after.CertName);
        Assert.Equal(350m, after.CertFee);
        Assert.Equal(5350m, after.TotalPrice);
        Assert.Equal(5350m, after.PaidAmount);
        Assert.Equal(0m, after.Remaining);
        Assert.Equal(DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd"), after.CertEnrolledOn);
    }

    // ─────────────────────────── flexible price ───────────────────────────

    [Theory]
    [InlineData(498)] // a bit under, a bit over, or exact — all of them settle the certificate
    [InlineData(502)]
    [InlineData(350)]
    public async Task Whatever_is_collected_becomes_the_fee_so_nothing_is_left_owing(decimal collected)
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var t = await RegisterPlainAsync(admin, phone: "0100000200" + (int)(collected % 10));

        var res = await AddCertAsync(admin, t.Id, cert.Id, collected, method.Id);
        res.EnsureSuccessStatusCode();
        var after = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;

        Assert.Equal(collected, after.CertFee);
        Assert.Equal(5000m + collected, after.TotalPrice);
        Assert.Equal(5000m + collected, after.PaidAmount);
        Assert.Equal(0m, after.Remaining);     // never short
        Assert.Equal("Full", after.PayType);   // and never re-opened as an installment plan
    }

    [Fact]
    public async Task An_outstanding_course_installment_is_untouched_by_the_certificate_payment()
    {
        // paying for a certificate must not look like paying off the course debt, nor deepen it
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var course = await admin.FirstCourseIdAsync();
        var res0 = await admin.RegisterTraineeAsync(course, null, 5000, 3000,
            due: DateOnly.FromDateTime(DateTime.Today.AddDays(30)).ToString("yyyy-MM-dd"),
            transferMethodId: method.Id, phone: "01000002011");
        res0.EnsureSuccessStatusCode();
        var t = (await res0.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal(2000m, t.Remaining);

        var res = await AddCertAsync(admin, t.Id, cert.Id, 500m, method.Id);
        res.EnsureSuccessStatusCode();
        var after = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;

        Assert.Equal(2000m, after.Remaining);       // still owes exactly the same course money
        Assert.Equal("Installment", after.PayType);
        Assert.Equal(3500m, after.PaidAmount);
        Assert.Equal(5500m, after.TotalPrice);
    }

    [Fact]
    public async Task A_zero_or_negative_amount_is_rejected()
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var t = await RegisterPlainAsync(admin, phone: "01000002021");

        Assert.Equal(HttpStatusCode.BadRequest, (await AddCertAsync(admin, t.Id, cert.Id, 0m, method.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddCertAsync(admin, t.Id, cert.Id, -50m, method.Id)).StatusCode);
    }

    // ─────────────────────────── dated on the enrollment day ───────────────────────────

    [Fact]
    public async Task The_money_lands_in_todays_closing_not_the_registration_days()
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var registeredOn = DateOnly.FromDateTime(DateTime.Today.AddDays(-10));
        var t = await RegisterPlainAsync(admin, methodId: method.Id, phone: "01000002031");
        await BackdateAsync(t.Id, registeredOn);

        async Task<MethodReconciliationDto> LineAsync(DateOnly day)
            => (await admin.GetFromJsonAsync<DailyClosingDto>(
                    $"/api/financials/daily-closing?date={day:yyyy-MM-dd}"))!
                .Lines.Single(l => l.Method == method.Name);

        var today = DateOnly.FromDateTime(DateTime.Today);
        var pastBefore = await LineAsync(registeredOn);
        var todayBefore = await LineAsync(today);

        (await AddCertAsync(admin, t.Id, cert.Id, 502m, method.Id)).EnsureSuccessStatusCode();

        // the registration day is exactly as it was - a closing already signed off cannot move
        var pastAfter = await LineAsync(registeredOn);
        Assert.Equal(pastBefore.TotalIncoming, pastAfter.TotalIncoming);
        Assert.Equal(pastBefore.IncomingBookings, pastAfter.IncomingBookings);

        // and today gained exactly the 502, booked as money received today
        var todayAfter = await LineAsync(today);
        Assert.Equal(todayBefore.IncomingInstallments + 502m, todayAfter.IncomingInstallments);
        Assert.Equal(todayBefore.TotalIncoming + 502m, todayAfter.TotalIncoming);
    }

    [Fact]
    public async Task The_certificate_fee_is_credited_to_the_account_that_received_it()
    {
        // the certificate may well be paid into a different account than the original registration
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var methods = (await admin.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!;
        var registrationAccount = methods[0];
        var certAccount = methods[1];
        var t = await RegisterPlainAsync(admin, total: 1000, paid: 1000,
            methodId: registrationAccount.Id, phone: "01000002041");

        async Task<decimal> BalAsync(string name)
            => (await admin.GetFromJsonAsync<PendingCommissionDto>("/api/commissions/pending"))!
                .Accounts.Single(a => a.Name == name).Balance;

        var registrationBefore = await BalAsync(registrationAccount.Name);
        var certBefore = await BalAsync(certAccount.Name);

        (await AddCertAsync(admin, t.Id, cert.Id, 400m, certAccount.Id)).EnsureSuccessStatusCode();

        // the registration account keeps its 1000 and gains nothing; the fee lands once, elsewhere
        Assert.Equal(registrationBefore, await BalAsync(registrationAccount.Name));
        Assert.Equal(certBefore + 400m, await BalAsync(certAccount.Name));
    }

    [Fact]
    public async Task The_payment_is_recorded_once_and_labelled_as_certificate_fees()
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var t = await RegisterPlainAsync(admin, methodId: method.Id, phone: "01000002051");

        (await AddCertAsync(admin, t.Id, cert.Id, 499m, method.Id, "دفع نقدي")).EnsureSuccessStatusCode();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        var payment = Assert.Single(await db.InstallmentPayments.Where(p => p.BookingId == t.Id).ToListAsync());
        Assert.Equal(499m, payment.Amount);
        Assert.Equal(DateOnly.FromDateTime(DateTime.Today), payment.PaidOn);
        Assert.Equal(method.Name, payment.TransferMethodName);
        Assert.Contains(cert.Name, payment.Note);
        Assert.Contains("دفع نقدي", payment.Note);
    }

    // ─────────────────────────── guards ───────────────────────────

    [Fact]
    public async Task A_trainee_who_already_has_a_certificate_cannot_be_enrolled_again()
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var course = await admin.FirstCourseIdAsync();
        var res0 = await admin.RegisterTraineeAsync(course, null, 5350, 5350,
            transferMethodId: method.Id, certificateTypeId: cert.Id, certFee: 350m, phone: "01000002061");
        res0.EnsureSuccessStatusCode();
        var t = (await res0.Content.ReadFromJsonAsync<TraineeDto>())!;

        var res = await AddCertAsync(admin, t.Id, cert.Id, 350m, method.Id);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        // and no second payment slipped in
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        Assert.Empty(await db.InstallmentPayments.Where(p => p.BookingId == t.Id).ToListAsync());
    }

    [Fact]
    public async Task A_withdrawn_trainee_cannot_be_enrolled()
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var t = await RegisterPlainAsync(admin, methodId: method.Id, phone: "01000002071");
        (await admin.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw",
            new { reason = "انسحاب", refundAmount = 0m, stance = "بدون استرداد" })).EnsureSuccessStatusCode();

        var res = await AddCertAsync(admin, t.Id, cert.Id, 350m, method.Id);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task An_account_must_be_chosen_so_the_day_can_be_reconciled()
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var t = await RegisterPlainAsync(admin, phone: "01000002081");

        Assert.Equal(HttpStatusCode.BadRequest, (await AddCertAsync(admin, t.Id, cert.Id, 350m, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddCertAsync(admin, t.Id, cert.Id, 350m, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task An_unknown_certificate_or_trainee_is_rejected()
    {
        var admin = await ClientAsAsync("admin");
        var method = await admin.FirstTransferMethodAsync();
        var cert = await CertAsync(admin);
        var t = await RegisterPlainAsync(admin, phone: "01000002091");

        Assert.Equal(HttpStatusCode.BadRequest, (await AddCertAsync(admin, t.Id, Guid.NewGuid(), 350m, method.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AddCertAsync(admin, Guid.NewGuid(), cert.Id, 350m, method.Id)).StatusCode);
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("ceo", true)]
    [InlineData("manager", true)]
    [InlineData("cs", false)]
    [InlineData("marketing", false)]
    public async Task Only_manager_ceo_and_admin_may_enroll_a_trainee(string role, bool allowed)
    {
        var admin = await ClientAsAsync("admin");
        var cert = await CertAsync(admin);
        var method = await admin.FirstTransferMethodAsync();
        var t = await RegisterPlainAsync(admin, methodId: method.Id, phone: "0100000210" + role.Length);

        var actor = await ClientAsAsync(role);
        var res = await AddCertAsync(actor, t.Id, cert.Id, 350m, method.Id);
        if (allowed) res.EnsureSuccessStatusCode();
        else Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
