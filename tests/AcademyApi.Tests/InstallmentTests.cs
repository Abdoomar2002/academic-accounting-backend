using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Trainees;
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
}
