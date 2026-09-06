using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Incentives;
using AcademyApi.Features.Trainees;
using AcademyApi.Features.Users;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// Booking ↔ customer-service is one-to-many with independent percentages totalling at least
/// 100% and at most the number of assigned users × 100%,
/// every share holder sees the trainee on their dashboard, and incentives are credited
/// proportionally. No split sent = the registering user owns 100% (old behavior).
/// </summary>
public class CsShareTests : IntegrationTestBase
{
    private async Task<Dictionary<string, Guid>> UsersByUsernameAsync(HttpClient anyClient)
    {
        var users = await anyClient.GetFromJsonAsync<List<AssignableUserDto>>("/api/users/assignable");
        var admin = await ClientAsAsync("admin");
        var full = await admin.GetFromJsonAsync<List<UserDto>>("/api/users");
        return full!.ToDictionary(u => u.Username, u => u.Id);
    }

    [Fact]
    public async Task Register_without_split_defaults_to_the_registering_user_at_100()
    {
        var cs = await ClientAsAsync("cs");
        var course = await cs.FirstCourseIdAsync();
        var res = await cs.RegisterTraineeAsync(course, null, 1000, 1000);
        res.EnsureSuccessStatusCode();
        var t = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;

        var share = Assert.Single(t.CsShares);
        Assert.Equal(100m, share.Percent);
        Assert.Equal("خدمة العملاء", share.UserName); // seeded cs full name
        Assert.Equal("خدمة العملاء", t.CsName);
    }

    [Fact]
    public async Task Register_with_a_50_50_split_stores_both_and_builds_the_display_name()
    {
        var cs = await ClientAsAsync("cs");
        var ids = await UsersByUsernameAsync(cs);
        var course = await cs.FirstCourseIdAsync();

        var res = await cs.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = ids["cs"], percent = 50m },
            new { userId = ids["manager"], percent = 50m },
        });
        res.EnsureSuccessStatusCode();
        var t = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;

        Assert.Equal(2, t.CsShares.Count);
        Assert.Contains(t.CsShares, s => s.UserName == "خدمة العملاء" && s.Percent == 50m);
        Assert.Contains(t.CsShares, s => s.UserName == "الإداري" && s.Percent == 50m);
        Assert.Contains("50", t.CsName); // joined display: "خدمة العملاء 50% + الإداري 50%"
    }

    [Theory]
    [InlineData(60, 50)]
    [InlineData(100, 100)]
    public async Task Two_person_assignment_from_100_through_200_is_accepted(int p1, int p2)
    {
        var cs = await ClientAsAsync("cs");
        var ids = await UsersByUsernameAsync(cs);
        var course = await cs.FirstCourseIdAsync();
        var res = await cs.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = ids["cs"], percent = (decimal)p1 },
            new { userId = ids["manager"], percent = (decimal)p2 },
        });
        res.EnsureSuccessStatusCode();
        var trainee = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal((decimal)(p1 + p2), trainee.CsShares.Sum(s => s.Percent));
    }

    [Fact]
    public async Task Combined_assignment_below_100_is_rejected()
    {
        var cs = await ClientAsAsync("cs");
        var ids = await UsersByUsernameAsync(cs);
        var course = await cs.FirstCourseIdAsync();

        var below = await cs.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = ids["cs"], percent = 40m },
            new { userId = ids["manager"], percent = 40m },
        });
        Assert.Equal(HttpStatusCode.BadRequest, below.StatusCode);
    }

    [Fact]
    public async Task Three_person_assignment_can_total_300()
    {
        var admin = await ClientAsAsync("admin");
        var ids = await UsersByUsernameAsync(admin);
        var course = await admin.FirstCourseIdAsync();

        var response = await admin.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = ids["cs"], percent = 100m },
            new { userId = ids["manager"], percent = 100m },
            new { userId = ids["admin"], percent = 100m },
        });
        response.EnsureSuccessStatusCode();
        var trainee = (await response.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal(300m, trainee.CsShares.Sum(s => s.Percent));
    }

    [Fact]
    public async Task An_individual_assignment_above_100_is_rejected()
    {
        var cs = await ClientAsAsync("cs");
        var ids = await UsersByUsernameAsync(cs);
        var course = await cs.FirstCourseIdAsync();

        var response = await cs.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = ids["cs"], percent = 101m },
            new { userId = ids["manager"], percent = 99m },
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Duplicate_user_or_unknown_user_in_split_is_rejected()
    {
        var cs = await ClientAsAsync("cs");
        var ids = await UsersByUsernameAsync(cs);
        var course = await cs.FirstCourseIdAsync();

        var dup = await cs.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = ids["cs"], percent = 50m },
            new { userId = ids["cs"], percent = 50m },
        });
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);

        var unknown = await cs.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = Guid.NewGuid(), percent = 100m },
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Every_share_holder_sees_the_trainee_and_others_do_not()
    {
        var manager = await ClientAsAsync("manager");
        var ids = await UsersByUsernameAsync(manager);
        var course = await manager.FirstCourseIdAsync();

        // the manager registers a trainee split with the cs user (manager 40 / cs 60)
        (await manager.RegisterTraineeAsync(course, null, 1000, 1000, name: "متدرب مشترك", csShares: new[]
        {
            new { userId = ids["manager"], percent = 40m },
            new { userId = ids["cs"], percent = 60m },
        })).EnsureSuccessStatusCode();
        // and another trainee owned by the manager alone (no split sent → manager 100%)
        (await manager.RegisterTraineeAsync(course, null, 1000, 1000, name: "متدرب خاص", phone: "01000000002"))
            .EnsureSuccessStatusCode();

        // the cs dashboard shows the shared trainee but not the manager-only one
        var cs = await ClientAsAsync("cs");
        var visible = (await cs.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
        Assert.Contains(visible, t => t.Name == "متدرب مشترك");
        Assert.DoesNotContain(visible, t => t.Name == "متدرب خاص");

        // manager-level dashboards see everything
        var all = (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
        Assert.Contains(all, t => t.Name == "متدرب مشترك");
        Assert.Contains(all, t => t.Name == "متدرب خاص");
    }

    [Fact]
    public async Task Update_replaces_the_split()
    {
        var manager = await ClientAsAsync("manager");
        var ids = await UsersByUsernameAsync(manager);
        var course = await manager.FirstCourseIdAsync();

        var reg = await manager.RegisterTraineeAsync(course, null, 1000, 1000);
        var t = (await reg.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Single(t.CsShares); // manager 100%

        // probe: the share must be persisted, not just present in the register response
        var fetched = (await manager.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Single(fetched.CsShares);

        var upd = await manager.PutAsJsonAsync($"/api/trainees/{t.Id}", new
        {
            csShares = new[]
            {
                new { userId = ids["manager"], percent = 70m },
                new { userId = ids["cs"], percent = 30m },
            },
        });
        upd.EnsureSuccessStatusCode();
        var after = (await upd.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal(2, after.CsShares.Count);
        Assert.Contains(after.CsShares, s => s.Percent == 70m);
        Assert.Contains(after.CsShares, s => s.Percent == 30m);
    }

    [Theory]
    [InlineData(75)]
    [InlineData(100)]
    public async Task Incentives_credit_each_user_by_their_independent_percentage(int secondPercent)
    {
        var cs = await ClientAsAsync("cs");
        var ids = await UsersByUsernameAsync(cs);
        var course = await cs.FirstCourseIdAsync();

        var before = (await cs.GetFromJsonAsync<List<UserIncentiveDto>>("/api/incentives/leaderboard"))!
            .ToDictionary(r => r.Username);

        // One booking, independently assigned at 100% to CS and the requested value to manager.
        (await cs.RegisterTraineeAsync(course, null, 1000, 1000, csShares: new[]
        {
            new { userId = ids["cs"], percent = 100m },
            new { userId = ids["manager"], percent = (decimal)secondPercent },
        })).EnsureSuccessStatusCode();

        var after = (await cs.GetFromJsonAsync<List<UserIncentiveDto>>("/api/incentives/leaderboard"))!
            .ToDictionary(r => r.Username);
        Assert.Equal(1m, after["cs"].BookingCount - before["cs"].BookingCount);
        Assert.Equal(1000m, after["cs"].TotalCollected - before["cs"].TotalCollected);
        Assert.Equal(80m, after["cs"].BaseSalary - before["cs"].BaseSalary);
        var expectedWeight = secondPercent / 100m;
        Assert.Equal(expectedWeight, after["manager"].BookingCount - before["manager"].BookingCount);
        Assert.Equal(1000m * expectedWeight, after["manager"].TotalCollected - before["manager"].TotalCollected);
        Assert.Equal(80m * expectedWeight, after["manager"].BaseSalary - before["manager"].BaseSalary);
    }
}
