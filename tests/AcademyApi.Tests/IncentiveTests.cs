using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Incentives;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class IncentiveTests : IntegrationTestBase
{
    private async Task RegisterN(HttpClient c, Guid course, Guid group, int n)
    {
        for (var i = 0; i < n; i++)
            (await c.RegisterTraineeAsync(course, group, 5000, 5000)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task My_incentive_binds_to_my_bookings_and_base_salary()
    {
        var c = await ClientAsAsync("manager");
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());
        await RegisterN(c, course, group, 3);

        var me = (await c.GetFromJsonAsync<UserIncentiveDto>("/api/incentives/me"))!;
        Assert.Equal(3, me.BookingCount);          // only MY bookings (seed bookings belong to admin)
        Assert.Equal(240m, me.BaseSalary);         // 3 × 80
        Assert.Equal(0, me.BonusPct);              // below the first (20) tier
        Assert.Equal(240m, me.TotalSalary);
        Assert.Equal(20m, me.NextTarget);
        Assert.Equal(17m, me.RemainingToNext);
    }

    [Fact]
    public async Task Reaching_tier_20_yields_10_percent_bonus()
    {
        var c = await ClientAsAsync("manager");
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());
        await RegisterN(c, course, group, 20);

        var me = (await c.GetFromJsonAsync<UserIncentiveDto>("/api/incentives/me"))!;
        Assert.Equal(20, me.BookingCount);
        Assert.Equal(10, me.BonusPct);
        Assert.Equal(1600m, me.BaseSalary);        // 20 × 80
        Assert.Equal(160m, me.BonusAmount);        // 10% of 1600
        Assert.Equal(1760m, me.TotalSalary);
        Assert.Equal(20m, me.AchievedTarget);
    }

    [Fact]
    public async Task Withdrawn_booking_earns_no_credit()
    {
        var c = await ClientAsAsync("manager");
        var (course, group) = (await c.FirstCourseIdAsync(), await c.FirstGroupIdAsync());
        var t = await (await c.RegisterTraineeAsync(course, group, 5000, 5000)).Content.ReadFromJsonAsync<TraineeDto>();
        await c.PostAsJsonAsync($"/api/trainees/{t!.Id}/withdraw", new { stance = "left" });

        var me = (await c.GetFromJsonAsync<UserIncentiveDto>("/api/incentives/me"))!;
        Assert.Equal(0, me.BookingCount);
    }

    [Fact]
    public async Task Leaderboard_ranks_by_count_and_is_visible_to_any_user()
    {
        var mgr = await ClientAsAsync("manager");
        var (course, group) = (await mgr.FirstCourseIdAsync(), await mgr.FirstGroupIdAsync());
        await RegisterN(mgr, course, group, 3);

        var cs = await ClientAsAsync("cs");
        await RegisterN(cs, course, group, 1);

        var board = (await cs.GetFromJsonAsync<List<UserIncentiveDto>>("/api/incentives/leaderboard"))!;
        var mgrRow = board.Single(r => r.Username == "manager");
        var csRow = board.Single(r => r.Username == "cs");
        Assert.Equal(3, mgrRow.BookingCount);
        Assert.Equal(1, csRow.BookingCount);
        Assert.True(mgrRow.Rank < csRow.Rank); // more bookings ⇒ higher rank
    }

    [Fact]
    public async Task Leaderboard_requires_authentication()
    {
        var res = await Factory.CreateClient().GetAsync("/api/incentives/leaderboard");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}
