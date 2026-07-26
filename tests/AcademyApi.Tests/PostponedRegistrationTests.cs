using System.Net;
using System.Net.Http.Json;
using AcademyApi.Domain;
using AcademyApi.Features.Trainees;
using AcademyApi.Infrastructure.Persistence;
using AcademyApi.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// Registering a trainee straight into the postponed record: one call, final state immediately,
/// and available to every role that may register (unlike postponing an EXISTING trainee, which
/// stays manager-only).
/// </summary>
public class PostponedRegistrationTests : IntegrationTestBase
{
    private static Task<HttpResponseMessage> RegisterAsync(HttpClient c, Guid course, Guid? group,
        bool postponed, string? statusNote, string phone = "01000000301", string name = "متدرب مؤجل") =>
        c.PostAsJsonAsync("/api/trainees", new
        {
            name,
            phone1 = phone,
            courseId = course,
            groupId = group,
            currency = 0,
            totalPrice = 5000m,
            paidAmount = 5000m,
            marketerName = "اختبار",
            postponed,
            statusNote,
        });

    [Fact]
    public async Task Customer_service_can_register_a_new_trainee_as_postponed()
    {
        // the bug: CS could register, then the follow-up manager-only postpone call failed with
        // 403 and left the trainee stuck as Active
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();

        var res = await RegisterAsync(cs, course, null, postponed: true, statusNote: "ظروف سفر");
        res.EnsureSuccessStatusCode();

        var t = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal("Postponed", t.Status);       // final state from the single call
        Assert.Equal("ظروف سفر", t.StatusNote);
        Assert.Null(t.GroupId);                    // holds no live group seat
        Assert.Equal(5000m, t.PaidAmount);         // the money is still recorded
    }

    [Fact]
    public async Task A_postponed_registration_never_holds_a_group_seat()
    {
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();
        var group = await cs.FirstGroupIdAsync();

        // even if a group is sent, a postponed trainee must not occupy it
        var res = await RegisterAsync(cs, course, group, postponed: true, statusNote: "تأجيل");
        res.EnsureSuccessStatusCode();
        Assert.Null((await res.Content.ReadFromJsonAsync<TraineeDto>())!.GroupId);
    }

    [Fact]
    public async Task Postponed_registration_requires_a_reason()
    {
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();
        var res = await RegisterAsync(cs, course, null, postponed: true, statusNote: "   ");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Normal_registration_is_unaffected()
    {
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();
        var group = await cs.FirstGroupIdAsync();

        var res = await RegisterAsync(cs, course, group, postponed: false, statusNote: null, phone: "01000000302");
        res.EnsureSuccessStatusCode();
        var t = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal("Active", t.Status);
        Assert.Equal(group, t.GroupId);
        Assert.Null(t.StatusNote);
    }

    [Fact]
    public async Task Postponed_registration_appears_in_the_postponed_list_immediately()
    {
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();
        (await RegisterAsync(cs, course, null, postponed: true, statusNote: "سفر", phone: "01000000303"))
            .EnsureSuccessStatusCode();

        var manager = await ClientAsAsync("manager");
        var postponed = (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=Postponed"))!;
        Assert.Contains(postponed, t => t.Phone1 == "01000000303");

        // and never shows up among the active trainees
        var active = (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=Active"))!;
        Assert.DoesNotContain(active, t => t.Phone1 == "01000000303");
    }

    [Fact]
    public async Task Postponed_registration_writes_the_same_history_entry_as_the_postpone_endpoint()
    {
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();
        var res = await RegisterAsync(cs, course, null, postponed: true, statusNote: "ظرف صحي", phone: "01000000304");
        var t = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        var change = await db.BookingStatusChanges.SingleAsync(c => c.BookingId == t.Id);
        Assert.Equal(TraineeStatus.Postponed, change.ToStatus);
        Assert.Equal("ظرف صحي", change.Reason);
    }

    [Fact]
    public async Task Postponing_an_EXISTING_trainee_is_still_manager_only()
    {
        // the separation the customer asked for: only the NEW-registration path is open to CS
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();
        var reg = await RegisterAsync(cs, course, null, postponed: false, statusNote: null, phone: "01000000305");
        var t = (await reg.Content.ReadFromJsonAsync<TraineeDto>())!;

        var res = await cs.PostAsJsonAsync($"/api/trainees/{t.Id}/postpone",
            new { reason = "محاولة", stance = "محاولة" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
