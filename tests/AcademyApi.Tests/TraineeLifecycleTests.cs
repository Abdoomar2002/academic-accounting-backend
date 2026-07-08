using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>Registration/installment rule + the Active→Postponed→Active / →Withdrawn state machine.</summary>
public class TraineeLifecycleTests : IntegrationTestBase
{
    private async Task<(HttpClient c, Guid course, Guid group)> SetupAsync(string role = "manager")
    {
        var c = await ClientAsAsync(role);
        return (c, await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());
    }

    private static async Task<TraineeDto> ReadAsync(HttpResponseMessage res)
    {
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    [Fact]
    public async Task Register_full_payment_is_full_and_zero_remaining()
    {
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000));
        Assert.Equal("Full", t.PayType);
        Assert.Equal(0m, t.Remaining);
        Assert.Equal("Active", t.Status);
    }

    [Fact]
    public async Task Register_partial_without_due_date_is_rejected()
    {
        var (c, course, group) = await SetupAsync();
        var res = await c.RegisterTraineeAsync(course, group, 5000, 2000, due: null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Register_partial_with_due_date_is_installment_with_remaining()
    {
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 2000, "15 يوليو"));
        Assert.Equal("Installment", t.PayType);
        Assert.Equal(3000m, t.Remaining);
        Assert.Equal("15 يوليو", t.InstallmentDueDate);
    }

    [Fact]
    public async Task Postpone_active_frees_group_and_keeps_payments()
    {
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 3000, "15 يوليو"));
        (await c.PostAsJsonAsync($"/api/trainees/{t.Id}/postpone", new { reason = "خدمة عسكرية", stance = "يعود لاحقاً" }))
            .EnsureSuccessStatusCode();

        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal("Postponed", got.Status);
        Assert.Null(got.GroupId); // seat freed
        Assert.Equal(3000m, got.PaidAmount); // financial record intact
    }

    [Fact]
    public async Task Postpone_non_active_is_rejected()
    {
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000));
        await c.PostAsJsonAsync($"/api/trainees/{t.Id}/postpone", new { reason = "r", stance = "s" });
        var second = await c.PostAsJsonAsync($"/api/trainees/{t.Id}/postpone", new { reason = "r", stance = "s" });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
    }

    [Fact]
    public async Task Reassign_postponed_back_to_a_group_reactivates()
    {
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000));
        await c.PostAsJsonAsync($"/api/trainees/{t.Id}/postpone", new { reason = "r", stance = "s" });

        (await c.PostAsJsonAsync($"/api/trainees/{t.Id}/reassign", new { groupId = group })).EnsureSuccessStatusCode();
        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal("Active", got.Status);
        Assert.Equal(group, got.GroupId);
    }

    [Fact]
    public async Task Reassign_non_postponed_is_rejected()
    {
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 5000));
        var res = await c.PostAsJsonAsync($"/api/trainees/{t.Id}/reassign", new { groupId = group });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Withdraw_records_refund_and_marks_withdrawn()
    {
        var (c, course, group) = await SetupAsync();
        var method = await c.FirstTransferMethodAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 3000, "15 يوليو"));
        (await c.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw",
            new { stance = "انسحب", refundAmount = 3000m, refundMethodId = (Guid?)method.Id })).EnsureSuccessStatusCode();

        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal("Withdrawn", got.Status);
        Assert.Equal(3000m, got.RefundAmount);
    }

    [Fact]
    public async Task Withdraw_without_refund_amount_means_no_refund()
    {
        // Contract with the frontend: it always sends an explicit number (0 = no refund).
        // A missing value must NOT silently become a full refund — that would fabricate an outflow.
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 3000, "15 يوليو"));
        (await c.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw",
            new { stance = "انسحب", refundAmount = (decimal?)null, refundMethodId = (Guid?)null })).EnsureSuccessStatusCode();

        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal("Withdrawn", got.Status);
        Assert.Equal(0m, got.RefundAmount);
    }

    [Fact]
    public async Task Withdraw_already_withdrawn_is_rejected()
    {
        var (c, course, group) = await SetupAsync();
        var t = await ReadAsync(await c.RegisterTraineeAsync(course, group, 5000, 3000, "15 يوليو"));
        await c.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw", new { stance = "x", refundAmount = (decimal?)null, refundMethodId = (Guid?)null });
        var second = await c.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw", new { stance = "x", refundAmount = (decimal?)null, refundMethodId = (Guid?)null });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
    }
}
