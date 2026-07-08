using System.Net.Http.Json;
using AcademyApi.Features.Expenses;
using AcademyApi.Features.Financials;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// Guards the two money-cycle correctness rules found in review:
/// (1) an installment is cash counted exactly once, on the day it arrives — never double-counted via
///     the booking's running PaidAmount; (2) a refund is booked as a real cash outflow on the withdrawal day.
/// </summary>
public class MoneyCycleTests : IntegrationTestBase
{
    private static Task<DailyClosingDto> ClosingAsync(HttpClient c)
        => c.GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing")!;

    [Fact]
    public async Task Installment_is_counted_once_not_twice()
    {
        var c = await ClientAsAsync("admin");
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());

        var before = await ClosingAsync(c);

        // down payment 2000 today, then a 1000 installment against the same booking today
        var t = (await (await c.RegisterTraineeAsync(course, group, total: 5000, paid: 2000, due: "15 يوليو"))
            .Content.ReadFromJsonAsync<TraineeDto>())!;
        (await c.PostAsJsonAsync("/api/installments", new { bookingId = t.Id, traineeName = t.Name, amount = 1000m }))
            .EnsureSuccessStatusCode();

        var after = await ClosingAsync(c);

        // Real cash in today for this trainee = 2000 + 1000 = 3000 (NOT 4000, which is the double-count bug).
        Assert.Equal(before.TotalIncoming + 3000m, after.TotalIncoming);
    }

    [Fact]
    public async Task Refund_is_booked_as_an_outflow_and_nets_to_zero()
    {
        var c = await ClientAsAsync("admin");
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());

        var before = await ClosingAsync(c);

        // full payer pays 5000 today, then withdraws with an explicit full refund today
        var method = await c.FirstTransferMethodAsync();
        var t = (await (await c.RegisterTraineeAsync(course, group, total: 5000, paid: 5000, transferMethodId: method.Id))
            .Content.ReadFromJsonAsync<TraineeDto>())!;
        (await c.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw",
            new { stance = "انسحب", refundAmount = 5000m, refundMethodId = (Guid?)method.Id })).EnsureSuccessStatusCode();

        var after = await ClosingAsync(c);

        Assert.Equal(before.TotalIncoming + 5000m, after.TotalIncoming);   // the 5000 genuinely came in
        Assert.Equal(before.TotalOutgoing + 5000m, after.TotalOutgoing);   // and the 5000 refund went out
        Assert.Equal(before.SystemBalance, after.SystemBalance);           // so the day nets to zero

        var expenses = (await c.GetFromJsonAsync<List<ExpenseDto>>("/api/expenses"))!;
        Assert.Contains(expenses, e => e.Type == "استرداد" && e.Amount == 5000m);
    }
}
