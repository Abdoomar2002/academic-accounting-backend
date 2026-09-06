using System.Net.Http.Json;
using AcademyApi.Features.Financials;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>Financial reconciliation business rules (per-method system vs actual balance).</summary>
public class DailyClosingTests : IntegrationTestBase
{
    private static readonly string Today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");

    private static async Task<DailyClosingDto> GetClosingAsync(HttpClient c)
        => (await c.GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing"))!;

    [Fact]
    public async Task Seeded_instapay_is_a_500_deficit()
    {
        var closing = await GetClosingAsync(await ClientAsAsync("admin"));
        var insta = closing.Lines.Single(l => l.Method == "انستاباي");

        Assert.Equal(6500m, insta.SystemBalance); // 5000 booking + 1500 installment
        Assert.Equal(6000m, insta.ActualBalance);
        Assert.Equal(-500m, insta.Difference);
        Assert.Equal("deficit", insta.Status);
        Assert.True(closing.HasMismatch);
        Assert.False(closing.Balanced);
    }

    [Fact]
    public async Task Totals_aggregate_incoming_minus_outgoing()
    {
        var closing = await GetClosingAsync(await ClientAsAsync("admin"));
        Assert.Equal(16500m, closing.TotalIncoming);
        Assert.Equal(3000m, closing.TotalOutgoing);
        Assert.Equal(13500m, closing.SystemBalance);
    }

    [Fact]
    public async Task Income_increases_its_accounts_daily_closing_and_system_balance()
    {
        var admin = await ClientAsAsync("admin");
        var method = await admin.FirstTransferMethodAsync();
        var before = await GetClosingAsync(admin);
        var beforeLine = before.Lines.SingleOrDefault(l => l.Method == method.Name);

        var created = await admin.PostAsJsonAsync("/api/incomes", new
        {
            type = "أخرى",
            description = "Daily closing income",
            amount = 250m,
            currency = 0,
            transferMethodId = method.Id,
            accountName = method.Name,
            date = Today,
        });
        created.EnsureSuccessStatusCode();

        var after = await GetClosingAsync(admin);
        var afterLine = after.Lines.Single(l => l.Method == method.Name);
        Assert.Equal((beforeLine?.IncomingIncomes ?? 0m) + 250m, afterLine.IncomingIncomes);
        Assert.Equal(before.TotalIncoming + 250m, after.TotalIncoming);
        Assert.Equal(before.SystemBalance + 250m, after.SystemBalance);
    }

    [Fact]
    public async Task Setting_actual_equal_to_system_clears_the_mismatch()
    {
        var c = await ClientAsAsync("admin");
        (await c.PutAsJsonAsync("/api/financials/daily-closing/actual",
            new { date = Today, methodName = "انستاباي", amount = (decimal?)6500 })).EnsureSuccessStatusCode();

        var closing = await GetClosingAsync(c);
        var insta = closing.Lines.Single(l => l.Method == "انستاباي");
        Assert.Equal("matched", insta.Status);
        Assert.Equal(0m, insta.Difference);
        Assert.False(closing.HasMismatch);
        Assert.True(closing.Balanced);
    }

    [Fact]
    public async Task Actual_above_system_is_a_surplus()
    {
        var c = await ClientAsAsync("admin");
        await c.PutAsJsonAsync("/api/financials/daily-closing/actual",
            new { date = Today, methodName = "فودافون كاش", amount = (decimal?)5000 });

        var vc = (await GetClosingAsync(c)).Lines.Single(l => l.Method == "فودافون كاش");
        Assert.Equal(1000m, vc.Difference); // system 4000, actual 5000
        Assert.Equal("surplus", vc.Status);
    }

    [Fact]
    public async Task Clearing_actual_sets_status_pending()
    {
        var c = await ClientAsAsync("admin");
        await c.PutAsJsonAsync("/api/financials/daily-closing/actual",
            new { date = Today, methodName = "فودافون كاش", amount = (decimal?)null });

        var vc = (await GetClosingAsync(c)).Lines.Single(l => l.Method == "فودافون كاش");
        Assert.Null(vc.ActualBalance);
        Assert.Equal("pending", vc.Status);
    }
}
