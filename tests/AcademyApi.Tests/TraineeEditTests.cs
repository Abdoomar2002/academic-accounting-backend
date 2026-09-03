using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class TraineeEditTests : IntegrationTestBase
{
    private async Task<(HttpClient c, TraineeDto t)> NewTraineeAsync(decimal total, decimal paid, string? due = null, string role = "manager")
    {
        var c = await ClientAsAsync(role);
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());
        var t = (await (await c.RegisterTraineeAsync(course, group, total, paid, due)).Content.ReadFromJsonAsync<TraineeDto>())!;
        return (c, t);
    }

    [Fact]
    public async Task Update_recomputes_remaining_and_paytype_server_side()
    {
        var (c, t) = await NewTraineeAsync(5000, 5000); // full
        var res = await c.PutAsJsonAsync($"/api/trainees/{t.Id}",
            new { totalPrice = 5000m, paidAmount = 2000m, installmentDueDate = "20 أغسطس" });
        res.EnsureSuccessStatusCode();
        var got = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal(3000m, got.Remaining);
        Assert.Equal("Installment", got.PayType);
    }

    [Fact]
    public async Task Update_to_partial_without_due_date_is_rejected()
    {
        var (c, t) = await NewTraineeAsync(5000, 5000);
        var res = await c.PutAsJsonAsync($"/api/trainees/{t.Id}", new { paidAmount = 1000m });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Update_persists_row_color_and_notes()
    {
        var (c, t) = await NewTraineeAsync(5000, 5000);
        await c.PutAsJsonAsync($"/api/trainees/{t.Id}", new { rowColor = "#d5f5e3", notes = "ملاحظة" });
        var got = (await c.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal("#d5f5e3", got.RowColor);
        Assert.Equal("ملاحظة", got.Notes);
    }

    [Fact]
    public async Task Update_accepts_referrals_as_a_lead_source()
    {
        var (c, t) = await NewTraineeAsync(5000, 5000);
        var response = await c.PutAsJsonAsync($"/api/trainees/{t.Id}", new { leadSource = 3 });
        response.EnsureSuccessStatusCode();

        var got = (await response.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal("Referrals", got.LeadSource);
    }

    [Fact]
    public async Task Admin_can_delete_a_booking()
    {
        var (_, t) = await NewTraineeAsync(5000, 5000);
        var admin = await ClientAsAsync("admin");
        var del = await admin.DeleteAsync($"/api/trainees/{t.Id}");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        var got = await admin.GetAsync($"/api/trainees/{t.Id}");
        Assert.Equal(HttpStatusCode.NotFound, got.StatusCode);
    }

    [Fact]
    public async Task Cs_cannot_delete_a_booking()
    {
        var (_, t) = await NewTraineeAsync(5000, 5000);
        var cs = await ClientAsAsync("cs");
        var del = await cs.DeleteAsync($"/api/trainees/{t.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, del.StatusCode);
    }
}
