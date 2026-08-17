using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Commissions;
using AcademyApi.Features.Expenses;
using AcademyApi.Features.Financials;
using AcademyApi.Features.Incentives;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// End-of-period commission payout: pay everyone at once out of one or more accounts, record the
/// run, reset the accrual, and hide the settled registrations from everyone but admin/CEO.
/// </summary>
public class CommissionSettlementTests : IntegrationTestBase
{
    private static Task<PendingCommissionDto> PendingAsync(HttpClient c) =>
        c.GetFromJsonAsync<PendingCommissionDto>("/api/commissions/pending")!;

    private static async Task<Guid> MethodIdAsync(HttpClient c, string name) =>
        (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First(m => m.Name == name).Id;

    /// <summary>Registers a paid booking so there is commission to settle and money in an account.</summary>
    private static async Task<TraineeDto> EarnAsync(HttpClient c, Guid method, decimal paid = 5000m,
        string phone = "01000000401", string name = "متدرب عمولة")
    {
        var course = await c.FirstCourseIdAsync();
        var res = await c.RegisterTraineeAsync(course, null, paid, paid, transferMethodId: method, name: name, phone: phone);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    /// <summary>Balance of one account right now (the DB is seeded with demo money, so tests compare deltas).</summary>
    private static async Task<decimal> BalanceAsync(HttpClient c, string name) =>
        (await PendingAsync(c)).Accounts.Single(a => a.Name == name).Balance;

    [Fact]
    public async Task Pending_lists_what_is_owed_and_each_account_balance()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var before = await BalanceAsync(admin, "CIB");
        await EarnAsync(admin, cib);

        var pending = await PendingAsync(admin);
        Assert.True(pending.TotalCommission > 0);
        Assert.NotEmpty(pending.Payouts);
        // the account that received the 5000 now shows it as available to pay from
        Assert.Equal(before + 5000m, pending.Accounts.Single(a => a.Name == "CIB").Balance);
    }

    [Fact]
    public async Task Settling_pays_everyone_from_one_account_and_books_the_expense()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib);

        var pending = await PendingAsync(admin);
        var total = pending.TotalCommission;
        var balanceBefore = pending.Accounts.Single(a => a.Name == "CIB").Balance;

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = total } },
            note = "عمولات الشهر",
        });
        res.EnsureSuccessStatusCode();
        var settlement = (await res.Content.ReadFromJsonAsync<SettlementDto>())!;

        Assert.Equal(total, settlement.TotalAmount);
        Assert.NotEmpty(settlement.Payouts);
        var source = Assert.Single(settlement.Sources);
        Assert.Equal("CIB", source.MethodName);
        Assert.Equal(balanceBefore, source.BalanceBefore); // captured for the audit trail

        // the cash really left the account
        Assert.Equal(balanceBefore - total, await BalanceAsync(admin, "CIB"));

        // ...as a real expense, so the financial pages agree
        var expenses = (await admin.GetFromJsonAsync<List<ExpenseDto>>("/api/expenses"))!;
        Assert.Contains(expenses, e => e.Type == "عمولات ورواتب" && e.Amount == total && e.AccountName == "CIB");
    }

    [Fact]
    public async Task Commission_can_be_drawn_from_several_accounts_at_once()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var vodafone = await MethodIdAsync(admin, "فودافون كاش");
        await EarnAsync(admin, cib, 5000m, "01000000402", "متدرب أ");
        await EarnAsync(admin, vodafone, 5000m, "01000000403", "متدرب ب");

        var pending = await PendingAsync(admin);
        var total = pending.TotalCommission;
        var cibBefore = pending.Accounts.Single(a => a.Name == "CIB").Balance;
        var vodaBefore = pending.Accounts.Single(a => a.Name == "فودافون كاش").Balance;
        var half = total / 2;

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[]
            {
                new { transferMethodId = cib, amount = half },
                new { transferMethodId = vodafone, amount = total - half },
            },
        });
        res.EnsureSuccessStatusCode();
        var settlement = (await res.Content.ReadFromJsonAsync<SettlementDto>())!;
        Assert.Equal(2, settlement.Sources.Count);
        Assert.Equal(total, settlement.Sources.Sum(s => s.Amount));

        // both accounts were debited by exactly what was taken from each
        var after = await PendingAsync(admin);
        Assert.Equal(cibBefore - half, after.Accounts.Single(a => a.Name == "CIB").Balance);
        Assert.Equal(vodaBefore - (total - half), after.Accounts.Single(a => a.Name == "فودافون كاش").Balance);
    }

    [Fact]
    public async Task The_withdrawn_total_must_equal_the_commission_owed()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib);
        var total = (await PendingAsync(admin)).TotalCommission;

        foreach (var wrong in new[] { total - 1m, total + 1m })
        {
            var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
            {
                sources = new[] { new { transferMethodId = cib, amount = wrong } },
            });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }
    }

    [Fact]
    public async Task Cannot_withdraw_more_than_an_account_holds()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib);
        var total = (await PendingAsync(admin)).TotalCommission;

        // a brand-new account holds nothing, so drawing anything from it must be refused
        var created = await admin.PostAsJsonAsync("/api/transfer-methods",
            new { name = "حساب فارغ", type = "كاش", category = 2 });
        created.EnsureSuccessStatusCode();
        var empty = (await created.Content.ReadFromJsonAsync<TransferMethodDto>())!.Id;

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = empty, amount = total } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("لا يكفي", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Settling_with_nothing_owed_is_rejected()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = 100m } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Settling_resets_the_accrued_commission()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib);
        var total = (await PendingAsync(admin)).TotalCommission;

        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = total } },
        })).EnsureSuccessStatusCode();

        // nothing is owed any more, and the leaderboard percentages are back to zero
        Assert.Equal(0m, (await PendingAsync(admin)).TotalCommission);
        var board = (await admin.GetFromJsonAsync<List<UserIncentiveDto>>("/api/incentives/leaderboard"))!;
        Assert.All(board, r => Assert.Equal(0m, r.TotalSalary));
    }

    [Fact]
    public async Task Settled_registrations_stay_visible_to_admin_and_ceo_only()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var t = await EarnAsync(admin, cib, 5000m, "01000000404", "متدرب مُصفّى");
        var total = (await PendingAsync(admin)).TotalCommission;
        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = total } },
        })).EnsureSuccessStatusCode();

        // admin + ceo keep it for review
        foreach (var role in new[] { "admin", "ceo" })
        {
            var reviewer = await ClientAsAsync(role);
            var list = (await reviewer.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
            Assert.Contains(list, x => x.Id == t.Id);
            Assert.True(list.Single(x => x.Id == t.Id).CommissionPaid);
        }

        // the working dashboards no longer show it
        foreach (var role in new[] { "manager", "cs" })
        {
            var worker = await ClientAsAsync(role);
            var list = (await worker.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
            Assert.DoesNotContain(list, x => x.Id == t.Id);
        }
    }

    [Fact]
    public async Task Reviewers_can_filter_paid_versus_unpaid()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var settled = await EarnAsync(admin, cib, 5000m, "01000000405", "متدرب مدفوع");
        var total = (await PendingAsync(admin)).TotalCommission;
        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = total } },
        })).EnsureSuccessStatusCode();

        // a newer registration is still owed
        var fresh = await EarnAsync(admin, cib, 1000m, "01000000406", "متدرب غير مدفوع");

        var paid = (await admin.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?commission=paid"))!;
        Assert.Contains(paid, x => x.Id == settled.Id);
        Assert.DoesNotContain(paid, x => x.Id == fresh.Id);

        var unpaid = (await admin.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?commission=unpaid"))!;
        Assert.Contains(unpaid, x => x.Id == fresh.Id);
        Assert.DoesNotContain(unpaid, x => x.Id == settled.Id);
    }

    [Fact]
    public async Task History_records_every_run_with_its_payouts_and_sources()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib);
        var total = (await PendingAsync(admin)).TotalCommission;
        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = total } },
            note = "تصفية يوليو",
        })).EnsureSuccessStatusCode();

        var history = (await admin.GetFromJsonAsync<List<SettlementDto>>("/api/commissions/history"))!;
        var run = Assert.Single(history);
        Assert.Equal(total, run.TotalAmount);
        Assert.Equal("تصفية يوليو", run.Note);
        Assert.Equal("المدير", run.ByName);
        Assert.NotEmpty(run.Payouts);
        Assert.NotEmpty(run.Sources);
        Assert.True(run.BookingCount > 0);
    }

    [Fact]
    public async Task The_payout_run_shows_up_in_the_daily_closing_as_money_out()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib);
        var before = (await admin.GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing"))!;
        var total = (await PendingAsync(admin)).TotalCommission;

        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = total } },
        })).EnsureSuccessStatusCode();

        var after = (await admin.GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing"))!;
        Assert.Equal(before.TotalOutgoing + total, after.TotalOutgoing);
    }

    [Theory]
    [InlineData("manager")]
    [InlineData("cs")]
    [InlineData("marketing")]
    public async Task Only_admin_level_users_may_see_or_pay_commissions(string role)
    {
        var client = await ClientAsAsync(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/commissions/pending")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/commissions/history")).StatusCode);
        var settle = await client.PostAsJsonAsync("/api/commissions/settle",
            new { sources = new[] { new { transferMethodId = Guid.NewGuid(), amount = 1m } } });
        Assert.Equal(HttpStatusCode.Forbidden, settle.StatusCode);
    }
}
