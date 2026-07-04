using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.DeleteRequests;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class DeleteRequestTests : IntegrationTestBase
{
    private async Task<Guid> NewBookingAsync()
    {
        var c = await ClientAsAsync("manager");
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());
        return (await (await c.RegisterTraineeAsync(course, group, 5000, 5000)).Content.ReadFromJsonAsync<TraineeDto>())!.Id;
    }

    [Fact]
    public async Task Cs_requests_then_admin_approves_and_booking_is_deleted()
    {
        var id = await NewBookingAsync();
        var cs = await ClientAsAsync("cs");
        (await cs.PostAsJsonAsync("/api/delete-requests", new { targetId = id, reason = "خطأ في التسجيل" })).EnsureSuccessStatusCode();

        var admin = await ClientAsAsync("admin");
        var pending = (await admin.GetFromJsonAsync<List<DeleteRequestDto>>("/api/delete-requests?status=pending"))!;
        var dr = Assert.Single(pending);
        Assert.Equal(id, dr.TargetId);

        (await admin.PostAsync($"/api/delete-requests/{dr.Id}/approve", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/trainees/{id}")).StatusCode);
    }

    [Fact]
    public async Task Admin_can_reject_a_request_and_booking_survives()
    {
        var id = await NewBookingAsync();
        var cs = await ClientAsAsync("cs");
        (await cs.PostAsJsonAsync("/api/delete-requests", new { targetId = id, reason = "غير مطلوب" })).EnsureSuccessStatusCode();

        var admin = await ClientAsAsync("admin");
        var dr = (await admin.GetFromJsonAsync<List<DeleteRequestDto>>("/api/delete-requests"))!.First();
        (await admin.PostAsync($"/api/delete-requests/{dr.Id}/reject", null)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/trainees/{id}")).StatusCode);
    }

    [Fact]
    public async Task Listing_requests_is_admin_only()
    {
        var cs = await ClientAsAsync("cs");
        Assert.Equal(HttpStatusCode.Forbidden, (await cs.GetAsync("/api/delete-requests")).StatusCode);
    }
}
