using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.DeleteRequests;
using AcademyApi.Features.Expenses;
using AcademyApi.Features.Financials;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// The full withdraw → accounting cycle on a single payment account:
/// register (money in) → withdraw with refund (money out, booked as an "استرداد" expense) →
/// daily-closing reconciliation matches the physically counted balance → deleting the booking
/// removes its whole financial trail. Plus the guard rails around refund amounts.
/// </summary>
public class WithdrawCycleTests : IntegrationTestBase
{
    private async Task<(HttpClient c, Guid course, Guid group, TransferMethodDto method)> SetupAsync()
    {
        var c = await ClientAsAsync("admin");
        return (c, await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync(), await c.FirstTransferMethodAsync());
    }

    private static Task<DailyClosingDto> ClosingAsync(HttpClient c)
        => c.GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing")!;

    private static MethodReconciliationDto Line(DailyClosingDto closing, string method)
        => closing.Lines.SingleOrDefault(l => l.Method == method)
           ?? new MethodReconciliationDto(method, "Other", 0, 0, 0, 0, 0, 0, null, 0, "pending");

    private static async Task<TraineeDto> ReadAsync(HttpResponseMessage res)
    {
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    private Task<HttpResponseMessage> WithdrawAsync(HttpClient c, Guid id, decimal? refund, Guid? methodId)
        => c.PostAsJsonAsync($"/api/trainees/{id}/withdraw",
            new { stance = "قرر عدم الاستكمال", refundAmount = refund, refundMethodId = methodId });

    // ── The exact business scenario: pay 5000 on X, withdraw 3000, account X must hold 2000 ──

    [Fact]
    public async Task Register_then_withdraw_leaves_the_net_on_the_account_and_reconciles()
    {
        var (c, course, group, x) = await SetupAsync();
        var before = Line(await ClosingAsync(c), x.Name);

        // student pays 5000 on account X
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: x.Id));
        var afterPay = Line(await ClosingAsync(c), x.Name);
        Assert.Equal(before.TotalIncoming + 5000m, afterPay.TotalIncoming);
        Assert.Equal(before.SystemBalance + 5000m, afterPay.SystemBalance);

        // student withdraws; manager refunds 3000 from X
        (await WithdrawAsync(c, t.Id, 3000m, x.Id)).EnsureSuccessStatusCode();
        var afterRefund = Line(await ClosingAsync(c), x.Name);
        Assert.Equal(afterPay.TotalIncoming, afterRefund.TotalIncoming);        // income is history — never erased
        Assert.Equal(before.Outgoing + 3000m, afterRefund.Outgoing);            // refund is a real outflow
        Assert.Equal(before.SystemBalance + 2000m, afterRefund.SystemBalance);  // X now holds net 2000 more

        // end of day: the manager counts the real money and enters exactly the system balance → matched
        var today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
        (await c.PutAsJsonAsync("/api/financials/daily-closing/actual",
            new { date = today, methodName = x.Name, amount = afterRefund.SystemBalance })).EnsureSuccessStatusCode();

        var reconciled = Line(await ClosingAsync(c), x.Name);
        Assert.Equal("matched", reconciled.Status);
        Assert.Equal(0m, reconciled.Difference);
    }

    [Fact]
    public async Task Refund_expense_lands_on_the_chosen_account_not_the_booking_account()
    {
        var (c, course, group, x) = await SetupAsync();
        var methods = (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!;
        var y = methods.First(m => m.Id != x.Id); // paid on X, refunded from Y

        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: x.Id));
        var beforeY = Line(await ClosingAsync(c), y.Name);

        (await WithdrawAsync(c, t.Id, 3000m, y.Id)).EnsureSuccessStatusCode();

        var afterY = Line(await ClosingAsync(c), y.Name);
        Assert.Equal(beforeY.Outgoing + 3000m, afterY.Outgoing);

        var expenses = (await c.GetFromJsonAsync<List<ExpenseDto>>("/api/expenses"))!;
        var refund = Assert.Single(expenses, e => e.Type == "استرداد" && e.Description!.Contains(t.Name));
        Assert.Equal(y.Name, refund.AccountName);
        Assert.Equal(3000m, refund.Amount);
    }

    // ── Guard rails on the refund amount ──

    [Fact]
    public async Task Negative_refund_is_rejected()
    {
        var (c, course, group, x) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: x.Id));
        var res = await WithdrawAsync(c, t.Id, -100m, x.Id);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Refund_larger_than_paid_is_rejected()
    {
        var (c, course, group, x) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: x.Id));
        var res = await WithdrawAsync(c, t.Id, 6000m, x.Id);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Refund_without_any_account_is_rejected()
    {
        // Booking has no transfer method and no refund account is chosen: the outflow would land in
        // the "غير محدد" bucket and the real account would never reconcile — must be refused.
        var (c, course, group, _) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: null));
        var res = await WithdrawAsync(c, t.Id, 3000m, null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Zero_refund_creates_no_expense()
    {
        var (c, course, group, x) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: x.Id));
        (await WithdrawAsync(c, t.Id, 0m, x.Id)).EnsureSuccessStatusCode();

        var expenses = (await c.GetFromJsonAsync<List<ExpenseDto>>("/api/expenses"))!;
        Assert.DoesNotContain(expenses, e => e.Type == "استرداد" && e.Description!.Contains(t.Name));
    }

    // ── A withdrawn trainee's balance is settled ──

    [Fact]
    public async Task Installment_on_withdrawn_trainee_is_rejected()
    {
        var (c, course, group, x) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 2000, "15 يوليو", transferMethodId: x.Id));
        (await WithdrawAsync(c, t.Id, 0m, x.Id)).EnsureSuccessStatusCode();

        var res = await c.PostAsJsonAsync("/api/installments", new { bookingId = t.Id, traineeName = t.Name, amount = 500m });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    // ── Deleting a withdrawn booking removes its whole financial trail ──

    [Fact]
    public async Task Direct_delete_removes_the_refund_expense_and_restores_the_closing()
    {
        var (c, course, group, x) = await SetupAsync();
        var baseline = Line(await ClosingAsync(c), x.Name);

        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: x.Id));
        (await WithdrawAsync(c, t.Id, 3000m, x.Id)).EnsureSuccessStatusCode();

        (await c.DeleteAsync($"/api/trainees/{t.Id}")).EnsureSuccessStatusCode();

        var expenses = (await c.GetFromJsonAsync<List<ExpenseDto>>("/api/expenses"))!;
        Assert.DoesNotContain(expenses, e => e.Type == "استرداد" && e.Description!.Contains(t.Name));

        // the day's books are exactly as if the booking never existed — no phantom outflow
        var after = Line(await ClosingAsync(c), x.Name);
        Assert.Equal(baseline.TotalIncoming, after.TotalIncoming);
        Assert.Equal(baseline.Outgoing, after.Outgoing);
    }

    [Fact]
    public async Task Approved_delete_request_also_removes_the_refund_expense()
    {
        var (admin, course, group, x) = await SetupAsync();
        var t = await ReadAsync(await admin.RegisterTraineeAsync(course, group, 5000, 5000, transferMethodId: x.Id));
        (await WithdrawAsync(admin, t.Id, 3000m, x.Id)).EnsureSuccessStatusCode();

        // a manager requests deletion; the admin approves it
        var manager = await ClientAsAsync("manager");
        (await manager.PostAsJsonAsync("/api/delete-requests", new { targetId = t.Id, reason = "تسجيل خاطئ" }))
            .EnsureSuccessStatusCode();
        var requests = (await admin.GetFromJsonAsync<List<DeleteRequestDto>>("/api/delete-requests"))!;
        var pending = requests.Single(r => r.TargetId == t.Id && r.Status == "pending");
        (await admin.PostAsJsonAsync($"/api/delete-requests/{pending.Id}/approve", new { })).EnsureSuccessStatusCode();

        var expenses = (await admin.GetFromJsonAsync<List<ExpenseDto>>("/api/expenses"))!;
        Assert.DoesNotContain(expenses, e => e.Type == "استرداد" && e.Description!.Contains(t.Name));
    }
}
