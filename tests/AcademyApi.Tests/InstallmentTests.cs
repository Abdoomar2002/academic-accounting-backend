using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Trainees;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Installments;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class InstallmentTests : IntegrationTestBase
{
    private async Task<(HttpClient c, TraineeDto t)> PartialTraineeAsync(decimal total, decimal paid)
    {
        var c = await ClientAsAsync("manager");
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());
        var res = await c.RegisterTraineeAsync(course, group, total, paid, "15 يوليو");
        res.EnsureSuccessStatusCode();
        return (c, (await res.Content.ReadFromJsonAsync<TraineeDto>())!);
    }

    [Fact]
    public async Task Recording_installment_updates_booking_balance()
    {
        var (c, t) = await PartialTraineeAsync(5000, 2000);
        var res = await c.PostAsJsonAsync("/api/installments",
            new { bookingId = t.Id, traineeName = t.Name, amount = 1000m });
        res.EnsureSuccessStatusCode();

        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal(3000m, got.PaidAmount);
        Assert.Equal(2000m, got.Remaining);
    }

    [Fact]
    public async Task Paying_remaining_balance_marks_booking_full()
    {
        var (c, t) = await PartialTraineeAsync(5000, 2000);
        await c.PostAsJsonAsync("/api/installments", new { bookingId = t.Id, traineeName = t.Name, amount = 3000m });

        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal(0m, got.Remaining);
        Assert.Equal("Full", got.PayType);
    }

    [Fact]
    public async Task Zero_amount_installment_is_rejected()
    {
        var c = await ClientAsAsync("manager");
        var res = await c.PostAsJsonAsync("/api/installments", new { traineeName = "x", amount = 0m });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Import_validation_matches_trainee_and_checks_batch_total()
    {
        var (c, t) = await PartialTraineeAsync(5000, 2000);
        var method = (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First().Name;
        var res = await c.PostAsJsonAsync("/api/installments/import/validate", new
        {
            rows = new[]
            {
                new { phone = t.Phone1, courseName = t.CourseName, transferName = method, amount = 2000m },
                new { phone = t.Phone1, courseName = t.CourseName, transferName = method, amount = 1500m },
            },
        });
        res.EnsureSuccessStatusCode();
        var check = (await res.Content.ReadFromJsonAsync<ImportInstallmentValidation>())!;
        Assert.False(check.Valid);
        Assert.Contains(check.Issues, x => x.Row == 2 && x.Field == "amount");
        Assert.Equal(t.Id, check.Preview[0].BookingId);
        Assert.Equal(3000m, check.Preview[0].CourseBalanceBefore);
        Assert.Equal(1000m, check.Preview[0].CourseBalanceAfter);
    }

    [Fact]
    public async Task Validated_import_records_payments_and_updates_trainee()
    {
        var (c, t) = await PartialTraineeAsync(5000, 2000);
        var method = (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First().Name;
        var rows = new[] { new { phone = t.Phone1, courseName = t.CourseName, transferName = method, amount = 1250m, paidOn = "2026-09-02" } };
        var res = await c.PostAsJsonAsync("/api/installments/import", new { rows });
        res.EnsureSuccessStatusCode();
        Assert.Equal(1, (await res.Content.ReadFromJsonAsync<ImportInstallmentsResult>())!.Imported);
        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal(3250m, got.PaidAmount);
        Assert.Equal(1750m, got.Remaining);
    }

    [Fact]
    public async Task Single_installment_cannot_exceed_course_balance()
    {
        var (c, t) = await PartialTraineeAsync(5000, 4500);
        var res = await c.PostAsJsonAsync("/api/installments", new { bookingId = t.Id, traineeName = t.Name, amount = 501m });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Invalid_batch_is_atomic_and_writes_no_partial_payment()
    {
        var (c, t) = await PartialTraineeAsync(5000, 2000);
        var method = (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First().Name;
        var response = await c.PostAsJsonAsync("/api/installments/import", new
        {
            rows = new object[]
            {
                new { phone = t.Phone1, courseName = t.CourseName, transferName = method, amount = 500m },
                new { phone = "01999999999", courseName = t.CourseName, transferName = method, amount = 500m },
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var unchanged = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal(2000m, unchanged.PaidAmount);
        Assert.Equal(3000m, unchanged.Remaining);
    }

    [Fact]
    public async Task Import_limit_explicitly_excludes_certificate_fee()
    {
        var (c, t) = await PartialTraineeAsync(5000, 2000);
        (await c.PutAsJsonAsync($"/api/trainees/{t.Id}", new { certFee = 500m, wantsCert = true })).EnsureSuccessStatusCode();
        var method = (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First().Name;

        var validation = await c.PostAsJsonAsync("/api/installments/import/validate", new
        {
            rows = new[] { new { bookingId = t.Id, transferName = method, amount = 2501m } },
        });
        validation.EnsureSuccessStatusCode();
        var check = (await validation.Content.ReadFromJsonAsync<ImportInstallmentValidation>())!;
        Assert.False(check.Valid);
        Assert.Equal(2500m, check.Preview.Single().CourseBalanceBefore);
        Assert.Contains(check.Issues, x => x.Field == "amount");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-date")]
    public async Task Import_rejects_missing_method_or_invalid_date(string paidOn)
    {
        var (c, t) = await PartialTraineeAsync(5000, 2000);
        var response = await c.PostAsJsonAsync("/api/installments/import/validate", new
        {
            rows = new[] { new { bookingId = t.Id, transferName = "method that does not exist", amount = 100m, paidOn } },
        });
        response.EnsureSuccessStatusCode();
        var check = (await response.Content.ReadFromJsonAsync<ImportInstallmentValidation>())!;
        Assert.False(check.Valid);
        Assert.Contains(check.Issues, x => x.Field == "transferName");
        if (paidOn.Length > 0) Assert.Contains(check.Issues, x => x.Field == "paidOn");
    }
}
