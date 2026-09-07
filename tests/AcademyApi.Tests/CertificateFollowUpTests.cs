using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AcademyApi.Domain;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Trainees;
using AcademyApi.Features.Users;
using AcademyApi.Infrastructure.Persistence;
using AcademyApi.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AcademyApi.Tests;

public class CertificateFollowUpTests : IntegrationTestBase
{
    private const int CsRole = 0;
    private const int TeamLeaderRole = 5;
    private const int SalariedCsRole = 6;

    private static async Task<CertificateTypeDto> CertificateAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<CertificateTypeDto>>("/api/certificate-types"))!.First();

    private static async Task<TraineeDto> RegisterWithCertificateAsync(
        HttpClient client, CertificateTypeDto certificate, string name, string phone, object? csShares = null)
    {
        var courseId = await client.FirstCourseIdAsync();
        var response = await client.RegisterTraineeAsync(
            courseId, null, 1350m, 1350m, name: name, phone: phone,
            certificateTypeId: certificate.Id, certFee: certificate.FeeEgp, csShares: csShares);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    private static async Task<UserDto> CreateUserAsync(
        HttpClient admin, string username, string fullName, int role, Guid? teamLeaderId = null)
    {
        var response = await admin.PostAsJsonAsync("/api/users", new
        {
            username,
            fullName,
            password = "pass1234",
            role,
            teamLeaderId,
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UserDto>())!;
    }

    private async Task<HttpClient> LoginAsync(string username)
    {
        var token = await Factory.LoginAsync(username, "pass1234")
                    ?? throw new InvalidOperationException($"login failed for {username}");
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Registration_later_enrollment_and_import_start_as_pending()
    {
        var admin = await ClientAsAsync("admin");
        var certificate = await CertificateAsync(admin);
        var method = await admin.FirstTransferMethodAsync();

        var registered = await RegisterWithCertificateAsync(
            admin, certificate, "شهادة عند التسجيل", "01000003001");
        AssertPending(registered);

        var courseId = await admin.FirstCourseIdAsync();
        var plainResponse = await admin.RegisterTraineeAsync(
            courseId, null, 1000m, 1000m, name: "شهادة لاحقاً", phone: "01000003002",
            transferMethodId: method.Id);
        plainResponse.EnsureSuccessStatusCode();
        var plain = (await plainResponse.Content.ReadFromJsonAsync<TraineeDto>())!;

        var laterResponse = await admin.PostAsJsonAsync($"/api/trainees/{plain.Id}/certificate", new
        {
            certificateTypeId = certificate.Id,
            amount = 350m,
            transferMethodId = method.Id,
            note = "دفع رسوم الشهادة",
        });
        laterResponse.EnsureSuccessStatusCode();
        AssertPending((await laterResponse.Content.ReadFromJsonAsync<TraineeDto>())!);

        var courseName = (await admin.GetFromJsonAsync<List<CourseDto>>("/api/courses"))!.First().Name;
        var importResponse = await admin.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[]
            {
                new
                {
                    name = "شهادة مستوردة",
                    phone = "01000003003",
                    amount = 1350m,
                    courseName,
                    transferName = method.Name,
                    wantsCert = true,
                    certFee = 350m,
                    certificateName = certificate.Name,
                },
            },
        });
        importResponse.EnsureSuccessStatusCode();

        var certificateRows = (await admin.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!;
        AssertPending(certificateRows.Single(row => row.Phone1 == "01000003003"));
    }

    [Fact]
    public async Task All_named_statuses_persist_and_status_updates_do_not_change_business_data()
    {
        var manager = await ClientAsAsync("manager");
        var certificate = await CertificateAsync(manager);
        var trainee = await RegisterWithCertificateAsync(
            manager, certificate, "متابعة الحالة", "01000003004");

        Booking before;
        int paymentCountBefore;
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            before = await db.Bookings.AsNoTracking().SingleAsync(row => row.Id == trainee.Id);
            paymentCountBefore = await db.InstallmentPayments.CountAsync(row => row.BookingId == trainee.Id);
        }

        foreach (var status in new[] { "Pending", "Processing", "Ready", "Received", "Cancelled" })
        {
            var response = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}/certificate-status", new
            {
                status,
                note = $"  ملاحظة {status}  ",
            });
            response.EnsureSuccessStatusCode();
            var updated = (await response.Content.ReadFromJsonAsync<TraineeDto>())!;
            Assert.Equal(status, updated.CertificateStatus);
            Assert.Equal($"ملاحظة {status}", updated.CertificateStatusNote);
            Assert.True(DateTimeOffset.TryParse(updated.CertificateStatusUpdatedAt, out _));
        }

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            var after = await db.Bookings.AsNoTracking().SingleAsync(row => row.Id == trainee.Id);
            Assert.Equal(before.TotalPrice, after.TotalPrice);
            Assert.Equal(before.PaidAmount, after.PaidAmount);
            Assert.Equal(before.Remaining, after.Remaining);
            Assert.Equal(before.PayType, after.PayType);
            Assert.Equal(before.Status, after.Status);
            Assert.Equal(before.GroupId, after.GroupId);
            Assert.Equal(before.CommissionSettlementId, after.CommissionSettlementId);
            Assert.Equal(paymentCountBefore,
                await db.InstallmentPayments.CountAsync(row => row.BookingId == trainee.Id));
        }

        var numeric = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}/certificate-status", new
            { status = "3", note = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, numeric.StatusCode);
        var unknown = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}/certificate-status", new
            { status = "Delivered", note = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        var longNote = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}/certificate-status", new
            { status = "Ready", note = new string('x', 1001) });
        Assert.Equal(HttpStatusCode.BadRequest, longNote.StatusCode);
    }

    [Fact]
    public async Task Certificate_list_includes_every_trainee_and_commission_state()
    {
        var admin = await ClientAsAsync("admin");
        var manager = await ClientAsAsync("manager");
        var certificate = await CertificateAsync(admin);
        var active = await RegisterWithCertificateAsync(admin, certificate, "شهادة نشطة", "01000003005");
        var postponed = await RegisterWithCertificateAsync(admin, certificate, "شهادة مؤجلة", "01000003006");
        var withdrawn = await RegisterWithCertificateAsync(admin, certificate, "شهادة منسحبة", "01000003007");
        var settled = await RegisterWithCertificateAsync(admin, certificate, "شهادة بعمولة مصفاة", "01000003008");

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            (await db.Bookings.FindAsync(postponed.Id))!.Status = TraineeStatus.Postponed;
            (await db.Bookings.FindAsync(withdrawn.Id))!.Status = TraineeStatus.Withdrawn;
            var settlement = new CommissionSettlement
            {
                BusinessDate = DateOnly.FromDateTime(DateTime.Today),
                ByName = "اختبار متابعة الشهادات",
                BookingCount = 1,
            };
            db.CommissionSettlements.Add(settlement);
            (await db.Bookings.FindAsync(settled.Id))!.CommissionSettlement = settlement;
            await db.SaveChangesAsync();
        }

        var ordinaryManagerList =
            (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=all"))!;
        Assert.DoesNotContain(ordinaryManagerList, row => row.Id == settled.Id);

        var certificates =
            (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!;
        Assert.Contains(certificates, row => row.Id == active.Id && row.Status == "Active");
        Assert.Contains(certificates, row => row.Id == postponed.Id && row.Status == "Postponed");
        Assert.Contains(certificates, row => row.Id == withdrawn.Id && row.Status == "Withdrawn");
        Assert.Contains(certificates, row => row.Id == settled.Id && row.CommissionPaid);
    }

    [Fact]
    public async Task Certificate_list_obeys_team_and_customer_service_visibility()
    {
        var admin = await ClientAsAsync("admin");
        var certificate = await CertificateAsync(admin);
        var leader = await CreateUserAsync(admin, "cert-leader", "قائد الشهادات", TeamLeaderRole);
        var member = await CreateUserAsync(admin, "cert-member", "عضو الشهادات", CsRole, leader.Id);
        var outsider = await CreateUserAsync(admin, "cert-outsider", "خارج فريق الشهادات", CsRole);
        var salaried = await CreateUserAsync(admin, "cert-salaried", "خدمة شهادات براتب", SalariedCsRole);

        var leaderClient = await LoginAsync("cert-leader");
        var memberClient = await LoginAsync("cert-member");
        var outsiderClient = await LoginAsync("cert-outsider");
        var salariedClient = await LoginAsync("cert-salaried");

        var leadersOwn = await RegisterWithCertificateAsync(
            leaderClient, certificate, "شهادة القائد", "01000003009");
        var membersOwn = await RegisterWithCertificateAsync(
            memberClient, certificate, "شهادة العضو", "01000003010");
        var outsidersOwn = await RegisterWithCertificateAsync(
            outsiderClient, certificate, "شهادة الغريب", "01000003011");
        var salariedOwn = await RegisterWithCertificateAsync(
            salariedClient, certificate, "شهادة براتب", "01000003012");
        var shared = await RegisterWithCertificateAsync(
            admin, certificate, "شهادة مشتركة", "01000003013",
            new[]
            {
                new { userId = member.Id, percent = 50m },
                new { userId = salaried.Id, percent = 50m },
            });

        var leaderRows =
            (await leaderClient.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!;
        Assert.Contains(leaderRows, row => row.Id == leadersOwn.Id);
        Assert.Contains(leaderRows, row => row.Id == membersOwn.Id);
        Assert.Contains(leaderRows, row => row.Id == shared.Id);
        Assert.DoesNotContain(leaderRows, row => row.Id == outsidersOwn.Id || row.Id == salariedOwn.Id);

        var memberRows =
            (await memberClient.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!;
        Assert.Contains(memberRows, row => row.Id == membersOwn.Id);
        Assert.Contains(memberRows, row => row.Id == shared.Id);
        Assert.DoesNotContain(memberRows, row => row.Id == leadersOwn.Id || row.Id == outsidersOwn.Id);

        var salariedRows =
            (await salariedClient.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!;
        Assert.Contains(salariedRows, row => row.Id == salariedOwn.Id);
        Assert.Contains(salariedRows, row => row.Id == shared.Id);
        Assert.DoesNotContain(salariedRows, row => row.Id == membersOwn.Id || row.Id == outsidersOwn.Id);
    }

    [Fact]
    public async Task Only_managers_can_update_status_and_switching_or_removing_a_certificate_resets_it()
    {
        var admin = await ClientAsAsync("admin");
        var manager = await ClientAsAsync("manager");
        var cs = await ClientAsAsync("cs");
        var certificate = await CertificateAsync(admin);
        var trainee = await RegisterWithCertificateAsync(
            admin, certificate, "إعادة ضبط الشهادة", "01000003014");

        var forbidden = await cs.PutAsJsonAsync($"/api/trainees/{trainee.Id}/certificate-status", new
            { status = "Received", note = "لا يجب حفظها" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        (await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}/certificate-status", new
            { status = "Received", note = "تم الاستلام" })).EnsureSuccessStatusCode();

        // Re-saving the same certificate while editing other trainee data must preserve progress.
        var sameCertificateResponse = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}", new
            { certificateTypeId = certificate.Id, notes = "تعديل عادي" });
        sameCertificateResponse.EnsureSuccessStatusCode();
        var sameCertificate = (await sameCertificateResponse.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal("Received", sameCertificate.CertificateStatus);
        Assert.Equal("تم الاستلام", sameCertificate.CertificateStatusNote);

        var createdType = await admin.PostAsJsonAsync("/api/certificate-types", new
            { name = "شهادة متابعة بديلة", feeEgp = 500m, feeUsd = 10m });
        createdType.EnsureSuccessStatusCode();
        var replacement = (await createdType.Content.ReadFromJsonAsync<CertificateTypeDto>())!;

        var switchedResponse = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}", new
            { certificateTypeId = replacement.Id });
        switchedResponse.EnsureSuccessStatusCode();
        var switched = (await switchedResponse.Content.ReadFromJsonAsync<TraineeDto>())!;
        AssertPending(switched);

        var clearedResponse = await manager.PutAsJsonAsync($"/api/trainees/{trainee.Id}", new
            { certificateTypeId = Guid.Empty, certFee = 0m });
        clearedResponse.EnsureSuccessStatusCode();
        var cleared = (await clearedResponse.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal("Pending", cleared.CertificateStatus);
        Assert.Null(cleared.CertificateStatusNote);
        Assert.Null(cleared.CertificateStatusUpdatedAt);
        Assert.DoesNotContain(
            (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees/certificates"))!,
            row => row.Id == trainee.Id);

        var courseId = await manager.FirstCourseIdAsync();
        var plainResponse = await manager.RegisterTraineeAsync(
            courseId, null, 1000m, 1000m, name: "بدون شهادة", phone: "01000003015");
        var plain = (await plainResponse.Content.ReadFromJsonAsync<TraineeDto>())!;
        var noCertificate = await manager.PutAsJsonAsync($"/api/trainees/{plain.Id}/certificate-status", new
            { status = "Ready", note = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, noCertificate.StatusCode);
    }

    private static void AssertPending(TraineeDto trainee)
    {
        Assert.Equal("Pending", trainee.CertificateStatus);
        Assert.Null(trainee.CertificateStatusNote);
        Assert.True(DateTimeOffset.TryParse(trainee.CertificateStatusUpdatedAt, out _));
    }
}
