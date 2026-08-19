using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Commissions;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// An account can be opened with the money it already holds. That opening balance counts toward
/// the running balance and is fixed for life — editing the account never changes it, because
/// rewriting it would retroactively alter every balance and reconciliation computed since.
/// </summary>
public class AccountInitialBalanceTests : IntegrationTestBase
{
    private static async Task<TransferMethodDto> CreateAsync(HttpClient admin, string name, decimal? initialBalance)
    {
        var res = await admin.PostAsJsonAsync("/api/transfer-methods",
            new { name, type = "حساب بنكي", category = 1, initialBalance });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TransferMethodDto>())!;
    }

    private static async Task<decimal> BalanceAsync(HttpClient admin, string name)
    {
        var pending = (await admin.GetFromJsonAsync<PendingCommissionDto>("/api/commissions/pending"))!;
        return pending.Accounts.Single(a => a.Name == name).Balance;
    }

    [Fact]
    public async Task An_account_can_be_opened_with_money_already_in_it()
    {
        var admin = await ClientAsAsync("admin");
        var created = await CreateAsync(admin, "بنك برصيد", 25000m);
        Assert.Equal(25000m, created.InitialBalance);

        // it is money the academy really holds, so it counts toward the account balance
        Assert.Equal(25000m, await BalanceAsync(admin, "بنك برصيد"));
    }

    [Fact]
    public async Task Omitting_the_opening_balance_means_zero()
    {
        var admin = await ClientAsAsync("admin");
        var created = await CreateAsync(admin, "بنك فارغ", null);
        Assert.Equal(0m, created.InitialBalance);
        Assert.Equal(0m, await BalanceAsync(admin, "بنك فارغ"));
    }

    [Fact]
    public async Task A_negative_opening_balance_is_rejected()
    {
        var admin = await ClientAsAsync("admin");
        var res = await admin.PostAsJsonAsync("/api/transfer-methods",
            new { name = "بنك سالب", type = "حساب بنكي", category = 1, initialBalance = -500m });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Editing_the_account_can_never_change_its_opening_balance()
    {
        var admin = await ClientAsAsync("admin");
        var created = await CreateAsync(admin, "بنك ثابت", 10000m);

        // rename it AND try to slip a different opening balance through
        var res = await admin.PutAsJsonAsync($"/api/transfer-methods/{created.Id}",
            new { name = "بنك ثابت - معدل", type = "كاش", category = 2, initialBalance = 999999m });
        res.EnsureSuccessStatusCode();

        var updated = (await res.Content.ReadFromJsonAsync<TransferMethodDto>())!;
        Assert.Equal("بنك ثابت - معدل", updated.Name); // the editable parts did change
        Assert.Equal(10000m, updated.InitialBalance);  // the opening balance did not
        Assert.Equal(10000m, await BalanceAsync(admin, "بنك ثابت - معدل"));
    }

    [Fact]
    public async Task The_opening_balance_is_the_starting_point_for_later_movements()
    {
        var admin = await ClientAsAsync("admin");
        var account = await CreateAsync(admin, "بنك متحرك", 1000m);

        // a trainee pays 5000 into it
        var course = await admin.FirstCourseIdAsync();
        (await admin.RegisterTraineeAsync(course, null, 5000, 5000, transferMethodId: account.Id, phone: "01000001101"))
            .EnsureSuccessStatusCode();
        Assert.Equal(6000m, await BalanceAsync(admin, "بنك متحرك"));

        // and an expense takes 500 out
        (await admin.PostAsJsonAsync("/api/expenses", new
        {
            type = "إيجار", amount = 500m, currency = 0,
            transferMethodId = account.Id, accountName = "بنك متحرك",
            date = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd"),
        })).EnsureSuccessStatusCode();
        Assert.Equal(5500m, await BalanceAsync(admin, "بنك متحرك"));
    }

    [Fact]
    public async Task Commission_can_be_paid_out_of_an_opening_balance()
    {
        // the opening money is spendable like any other — it is not a display-only figure
        var admin = await ClientAsAsync("admin");
        var account = await CreateAsync(admin, "بنك للصرف", 50000m);
        var course = await admin.FirstCourseIdAsync();
        (await admin.RegisterTraineeAsync(course, null, 1000, 1000, phone: "01000001102")).EnsureSuccessStatusCode();

        var pending = (await admin.GetFromJsonAsync<PendingCommissionDto>("/api/commissions/pending"))!;
        var res = await admin.PostAsJsonAsync("/api/commissions/settle", new
        {
            sources = new[] { new { transferMethodId = account.Id, amount = pending.TotalPayable } },
        });
        res.EnsureSuccessStatusCode();
        Assert.Equal(50000m - pending.TotalPayable, await BalanceAsync(admin, "بنك للصرف"));
    }
}
