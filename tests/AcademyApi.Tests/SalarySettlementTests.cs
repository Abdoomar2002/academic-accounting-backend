using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Commissions;
using AcademyApi.Features.Trainees;
using AcademyApi.Features.Users;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// Salaries are per-user and only a starting figure: at month end the admin/CEO decides the
/// amount actually paid, which may be raised, lowered, or even negative (a net deduction).
/// Commission is always recomputed server-side and can never be set by the client.
/// </summary>
public class SalarySettlementTests : IntegrationTestBase
{
    private static async Task<UserDto> CreateUserAsync(HttpClient admin, string username, string fullName,
        int role = 0, decimal monthlySalary = 0m)
    {
        var res = await admin.PostAsJsonAsync("/api/users",
            new { username, fullName, password = "pass1234", role, monthlySalary });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<UserDto>())!;
    }

    private static Task<PendingCommissionDto> PendingAsync(HttpClient c) =>
        c.GetFromJsonAsync<PendingCommissionDto>("/api/commissions/pending")!;

    private static async Task<Guid> MethodIdAsync(HttpClient c, string name) =>
        (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First(m => m.Name == name).Id;

    private static async Task EarnAsync(HttpClient c, Guid method, string phone, decimal paid = 5000m)
    {
        var course = await c.FirstCourseIdAsync();
        (await c.RegisterTraineeAsync(course, null, paid, paid, transferMethodId: method, phone: phone))
            .EnsureSuccessStatusCode();
    }

    // ── The salary lives on the user ──

    [Fact]
    public async Task Any_user_can_be_given_a_salary_regardless_of_role()
    {
        var admin = await ClientAsAsync("admin");
        var manager = await CreateUserAsync(admin, "mgr9", "إداري براتب", role: 2, monthlySalary: 4500m);
        Assert.Equal(4500m, manager.MonthlySalary);

        // and it shows up as owed even though he registered nothing
        var pending = await PendingAsync(admin);
        var line = pending.Payouts.Single(p => p.UserName == "إداري براتب");
        Assert.Equal(4500m, line.Salary);
        Assert.Equal(0m, line.Commission);
    }

    [Fact]
    public async Task A_salary_can_be_changed_later()
    {
        var admin = await ClientAsAsync("admin");
        var u = await CreateUserAsync(admin, "cs30", "موظف", monthlySalary: 1000m);
        var res = await admin.PutAsJsonAsync($"/api/users/{u.Id}", new { monthlySalary = 2500m });
        res.EnsureSuccessStatusCode();
        Assert.Equal(2500m, (await res.Content.ReadFromJsonAsync<UserDto>())!.MonthlySalary);
    }

    [Fact]
    public async Task Users_with_no_salary_and_no_commission_are_not_listed()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "cs31", "بلا شيء");
        var pending = await PendingAsync(admin);
        Assert.DoesNotContain(pending.Payouts, p => p.UserName == "بلا شيء");
    }

    // ── Commission and salary are reported separately ──

    [Fact]
    public async Task Pending_separates_commission_from_salary()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await CreateUserAsync(admin, "cs32", "موظف براتب", monthlySalary: 2000m);
        await EarnAsync(admin, cib, "01000000901"); // commission for the admin

        var pending = await PendingAsync(admin);
        Assert.Equal(2000m, pending.TotalSalaries);
        Assert.True(pending.TotalCommission > 0);
        Assert.Equal(pending.TotalCommission + pending.TotalSalaries, pending.TotalPayable);
    }

    // ── Month-end adjustment, either direction ──

    [Fact]
    public async Task The_admin_can_raise_the_salary_for_the_month()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var u = await CreateUserAsync(admin, "cs33", "مكافأة", monthlySalary: 1000m);
        await EarnAsync(admin, cib, "01000000902");

        var basePending = await PendingAsync(admin);
        var raised = basePending.TotalPayable + 500m; // 1000 → 1500

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = raised } },
            salaries = new[] { new { userId = u.Id, amount = 1500m } },
            note = "مكافأة إضافية",
        });
        res.EnsureSuccessStatusCode();
        var settlement = (await res.Content.ReadFromJsonAsync<SettlementDto>())!;
        Assert.Equal(1500m, settlement.Payouts.Single(p => p.UserName == "مكافأة").Salary);
        Assert.Equal(raised, settlement.TotalAmount);
    }

    [Fact]
    public async Task The_admin_can_lower_the_salary_or_make_it_negative()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var u = await CreateUserAsync(admin, "cs34", "خصم", monthlySalary: 1000m);
        await EarnAsync(admin, cib, "01000000903");

        var basePending = await PendingAsync(admin);
        // a deduction: this person's salary line becomes -200 instead of +1000
        var lowered = basePending.TotalPayable - 1200m;

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = lowered } },
            salaries = new[] { new { userId = u.Id, amount = -200m } },
            note = "خصم غياب",
        });
        res.EnsureSuccessStatusCode();
        var settlement = (await res.Content.ReadFromJsonAsync<SettlementDto>())!;
        var line = settlement.Payouts.Single(p => p.UserName == "خصم");
        Assert.Equal(-200m, line.Salary);
        Assert.Equal(-200m, line.Amount); // no commission of their own, so the deduction stands
        Assert.Equal(lowered, settlement.TotalAmount);
    }

    [Fact]
    public async Task An_untouched_salary_falls_back_to_the_users_own_figure()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await CreateUserAsync(admin, "cs35", "افتراضي", monthlySalary: 700m);
        await EarnAsync(admin, cib, "01000000904");

        var pending = await PendingAsync(admin);
        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = pending.TotalPayable } },
        });
        res.EnsureSuccessStatusCode();
        var settlement = (await res.Content.ReadFromJsonAsync<SettlementDto>())!;
        Assert.Equal(700m, settlement.Payouts.Single(p => p.UserName == "افتراضي").Salary);
    }

    [Fact]
    public async Task The_withdrawn_total_must_match_the_adjusted_total()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        var u = await CreateUserAsync(admin, "cs36", "تحقق", monthlySalary: 1000m);
        await EarnAsync(admin, cib, "01000000905");
        var pending = await PendingAsync(admin);

        // adjusting the salary down by 400 but still withdrawing the old total must be refused
        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = pending.TotalPayable } },
            salaries = new[] { new { userId = u.Id, amount = 600m } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task A_salary_only_run_pays_without_any_registrations()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib, "01000000906"); // money in the account to pay from
        var firstTotal = (await PendingAsync(admin)).TotalPayable;
        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = firstTotal } },
        })).EnsureSuccessStatusCode();

        // now only a salary is outstanding — no unsettled bookings at all
        await CreateUserAsync(admin, "cs37", "راتب فقط", monthlySalary: 800m);
        var pending = await PendingAsync(admin);
        Assert.Equal(0m, pending.TotalCommission);
        Assert.Equal(800m, pending.TotalPayable);

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = 800m } },
            note = "رواتب فقط",
        });
        res.EnsureSuccessStatusCode();
        Assert.Equal(800m, (await res.Content.ReadFromJsonAsync<SettlementDto>())!.TotalAmount);
    }

    [Fact]
    public async Task Nothing_payable_is_rejected()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib, "01000000907");
        var total = (await PendingAsync(admin)).TotalPayable;
        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = total } },
        })).EnsureSuccessStatusCode();

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = 10m } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task History_keeps_the_commission_and_salary_breakdown()
    {
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await CreateUserAsync(admin, "cs38", "تفصيل", monthlySalary: 900m);
        await EarnAsync(admin, cib, "01000000908");
        var pending = await PendingAsync(admin);
        (await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = pending.TotalPayable } },
        })).EnsureSuccessStatusCode();

        var history = (await admin.GetFromJsonAsync<List<SettlementDto>>("/api/commissions/history"))!;
        var run = history.First();
        var salaryLine = run.Payouts.Single(p => p.UserName == "تفصيل");
        Assert.Equal(900m, salaryLine.Salary);
        Assert.Equal(0m, salaryLine.Commission);
        // the earner's line keeps its commission with no salary
        Assert.Contains(run.Payouts, p => p.Commission > 0 && p.Salary == 0m);
    }

    [Fact]
    public async Task A_client_cannot_inflate_its_own_commission()
    {
        // only salaries are client-supplied; commission is always recomputed
        var admin = await ClientAsAsync("admin");
        var cib = await MethodIdAsync(admin, "CIB");
        await EarnAsync(admin, cib, "01000000909");
        var real = await PendingAsync(admin);

        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = cib, amount = real.TotalPayable + 5000m } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
