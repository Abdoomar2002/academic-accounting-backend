using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Incentives;
using AcademyApi.Features.Trainees;
using AcademyApi.Features.Users;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// The team-leader role: leads a group of customer-service users, sees everything they register
/// (read-only), earns the full fee on his OWN registrations, and a 15 override on each of theirs
/// (out of which the registrar keeps 65).
/// </summary>
public class TeamLeaderTests : IntegrationTestBase
{
    private const int TeamLeaderRole = 5;
    private const int CsRole = 0;

    private static async Task<UserDto> CreateUserAsync(HttpClient admin, string username, string fullName,
        int role, Guid? teamLeaderId = null)
    {
        var res = await admin.PostAsJsonAsync("/api/users", new
        {
            username, fullName, password = "pass1234", role, teamLeaderId,
        });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<UserDto>())!;
    }

    private async Task<HttpClient> LoginAsync(string username)
    {
        var token = await Factory.LoginAsync(username, "pass1234")
                    ?? throw new InvalidOperationException($"login failed for {username}");
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<TraineeDto> RegisterAsync(HttpClient c, string name, string phone)
    {
        var course = await c.FirstCourseIdAsync();
        var response = await c.RegisterTraineeAsync(course, null, 1000, 1000, name: name, phone: phone);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    private static async Task<UserIncentiveDto> BoardRowAsync(HttpClient c, string username)
    {
        var board = (await c.GetFromJsonAsync<List<UserIncentiveDto>>("/api/incentives/leaderboard"))!;
        return board.Single(r => r.Username == username);
    }

    // ── Team membership ──

    [Fact]
    public async Task A_cs_user_can_be_assigned_to_a_team_leader()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl1", "قائد الفريق", TeamLeaderRole);
        var member = await CreateUserAsync(admin, "cs1", "عضو الفريق", CsRole, leader.Id);

        Assert.Equal("TeamLeader", leader.Role);
        Assert.Equal(leader.Id, member.TeamLeaderId);
        // the create response must carry the leader's name, not just the id
        Assert.Equal("قائد الفريق", member.TeamLeaderName);

        var users = (await admin.GetFromJsonAsync<List<UserDto>>("/api/users"))!;
        Assert.Equal("قائد الفريق", users.Single(u => u.Username == "cs1").TeamLeaderName);
    }

    [Fact]
    public async Task Only_an_actual_team_leader_can_lead_a_team()
    {
        var admin = await ClientAsAsync("admin");
        var plainCs = await CreateUserAsync(admin, "cs2", "خدمة عادية", CsRole);
        var res = await admin.PostAsJsonAsync("/api/users", new
        {
            username = "cs3", fullName = "عضو", password = "pass1234", role = CsRole, teamLeaderId = plainCs.Id,
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("ليس قائد فريق", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_user_cannot_lead_themselves()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl2", "قائد", TeamLeaderRole);
        var res = await admin.PutAsJsonAsync($"/api/users/{leader.Id}", new { teamLeaderId = leader.Id });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task A_member_can_be_removed_from_the_team()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl3", "قائد", TeamLeaderRole);
        var member = await CreateUserAsync(admin, "cs4", "عضو", CsRole, leader.Id);

        var res = await admin.PutAsJsonAsync($"/api/users/{member.Id}", new { teamLeaderId = Guid.Empty });
        res.EnsureSuccessStatusCode();
        Assert.Null((await res.Content.ReadFromJsonAsync<UserDto>())!.TeamLeaderId);
    }

    // ── The 65 / 15 commission split ──

    [Fact]
    public async Task A_team_members_booking_pays_the_member_65_and_the_leader_15()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl4", "قائد الفريق", TeamLeaderRole);
        await CreateUserAsync(admin, "cs5", "عضو الفريق", CsRole, leader.Id);

        var member = await LoginAsync("cs5");
        await RegisterAsync(member, "متدرب الفريق", "01000000501");

        Assert.Equal(65m, (await BoardRowAsync(admin, "cs5")).BaseSalary);
        Assert.Equal(15m, (await BoardRowAsync(admin, "tl4")).BaseSalary);
    }

    [Fact]
    public async Task A_leaders_own_booking_pays_him_the_full_fee()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "tl5", "قائد", TeamLeaderRole);

        var leaderClient = await LoginAsync("tl5");
        await RegisterAsync(leaderClient, "متدرب القائد", "01000000502");

        // registers like any customer-service user: the whole 80, no split
        var row = await BoardRowAsync(admin, "tl5");
        Assert.Equal(80m, row.BaseSalary);
        Assert.Equal(1m, row.BookingCount);
    }

    [Fact]
    public async Task A_cs_user_with_no_leader_still_earns_the_full_fee()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "cs6", "بدون فريق", CsRole);
        var solo = await LoginAsync("cs6");
        await RegisterAsync(solo, "متدرب فردي", "01000000503");

        Assert.Equal(80m, (await BoardRowAsync(admin, "cs6")).BaseSalary);
    }

    [Fact]
    public async Task The_override_does_not_inflate_the_leaders_own_tier_count()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl6", "قائد", TeamLeaderRole);
        await CreateUserAsync(admin, "cs7", "عضو", CsRole, leader.Id);
        var member = await LoginAsync("cs7");
        await RegisterAsync(member, "متدرب ١", "01000000504");
        await RegisterAsync(member, "متدرب ٢", "01000000505");

        var row = await BoardRowAsync(admin, "tl6");
        Assert.Equal(30m, row.BaseSalary);   // 2 × 15 override
        Assert.Equal(0m, row.BookingCount);  // but they are not HIS registrations
    }

    [Fact]
    public async Task A_split_registration_splits_the_override_too()
    {
        // two members of the same team share one booking 50/50 → each earns 32.5, leader 15 total
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl7", "قائد", TeamLeaderRole);
        var a = await CreateUserAsync(admin, "cs8", "عضو أ", CsRole, leader.Id);
        var bUser = await CreateUserAsync(admin, "cs9", "عضو ب", CsRole, leader.Id);

        var client = await LoginAsync("cs8");
        var course = await client.FirstCourseIdAsync();
        (await client.RegisterTraineeAsync(course, null, 1000, 1000, name: "متدرب مشترك", phone: "01000000506",
            csShares: new[]
            {
                new { userId = a.Id, percent = 50m },
                new { userId = bUser.Id, percent = 50m },
            })).EnsureSuccessStatusCode();

        Assert.Equal(32.5m, (await BoardRowAsync(admin, "cs8")).BaseSalary);
        Assert.Equal(32.5m, (await BoardRowAsync(admin, "cs9")).BaseSalary);
        Assert.Equal(15m, (await BoardRowAsync(admin, "tl7")).BaseSalary); // 2 × 7.5
    }

    [Fact]
    public async Task The_override_is_included_when_commissions_are_paid_out()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl8", "قائد التصفية", TeamLeaderRole);
        await CreateUserAsync(admin, "cs10", "عضو التصفية", CsRole, leader.Id);
        var member = await LoginAsync("cs10");
        await RegisterAsync(member, "متدرب عمولة", "01000000507");

        var pending = (await admin.GetFromJsonAsync<Features.Commissions.PendingCommissionDto>("/api/commissions/pending"))!;
        Assert.Contains(pending.Payouts, p => p.UserName == "عضو التصفية" && p.Amount == 65m);
        Assert.Contains(pending.Payouts, p => p.UserName == "قائد التصفية" && p.Amount == 15m);
    }

    // ── Visibility: sees the team, edits nothing ──

    [Fact]
    public async Task A_team_leader_sees_his_teams_registrations_and_his_own()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl9", "قائد", TeamLeaderRole);
        await CreateUserAsync(admin, "cs11", "عضو", CsRole, leader.Id);
        await CreateUserAsync(admin, "cs12", "غريب", CsRole); // not on the team

        var member = await LoginAsync("cs11");
        await RegisterAsync(member, "متدرب العضو", "01000000508");
        var outsider = await LoginAsync("cs12");
        await RegisterAsync(outsider, "متدرب غريب", "01000000509");
        var leaderClient = await LoginAsync("tl9");
        await RegisterAsync(leaderClient, "متدرب القائد", "01000000510");

        var visible = (await leaderClient.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
        Assert.Contains(visible, t => t.Name == "متدرب العضو");   // his team's
        Assert.Contains(visible, t => t.Name == "متدرب القائد");  // his own
        Assert.DoesNotContain(visible, t => t.Name == "متدرب غريب"); // another team's
    }

    [Fact]
    public async Task Every_team_leader_read_surface_is_limited_to_their_own_team()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "scope-leader", "قائد النطاق", TeamLeaderRole);
        var member = await CreateUserAsync(admin, "scope-member", "عضو النطاق", CsRole, leader.Id);
        var otherLeader = await CreateUserAsync(admin, "other-leader", "قائد آخر", TeamLeaderRole);
        var outsider = await CreateUserAsync(admin, "other-member", "عضو فريق آخر", CsRole, otherLeader.Id);

        var leaderClient = await LoginAsync("scope-leader");
        var memberClient = await LoginAsync("scope-member");
        var outsiderClient = await LoginAsync("other-member");
        var ownBooking = await RegisterAsync(leaderClient, "متدرب القائد", "01000000520");
        var teamBooking = await RegisterAsync(memberClient, "متدرب العضو", "01000000521");
        var outsideBooking = await RegisterAsync(outsiderClient, "متدرب الفريق الآخر", "01000000522");

        Assert.Equal(HttpStatusCode.OK, (await leaderClient.GetAsync($"/api/trainees/{ownBooking.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await leaderClient.GetAsync($"/api/trainees/{teamBooking.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await leaderClient.GetAsync($"/api/trainees/{outsideBooking.Id}")).StatusCode);

        var assignable = (await leaderClient.GetFromJsonAsync<List<AssignableUserDto>>("/api/users/assignable"))!;
        Assert.Equal(new[] { leader.Id, member.Id }.Order(), assignable.Select(u => u.Id).Order());

        var leaderboard = (await leaderClient.GetFromJsonAsync<List<UserIncentiveDto>>("/api/incentives/leaderboard"))!;
        Assert.Equal(new[] { leader.Id, member.Id }.Order(), leaderboard.Select(u => u.UserId).Order());
        Assert.DoesNotContain(leaderboard, u => u.UserId == outsider.Id || u.UserId == otherLeader.Id);

        var course = await leaderClient.FirstCourseIdAsync();
        var crossTeamShare = await leaderClient.RegisterTraineeAsync(
            course, null, 1000, 1000, name: "توزيع خارج الفريق", phone: "01000000523",
            csShares: new[]
            {
                new { userId = leader.Id, percent = 100m },
                new { userId = outsider.Id, percent = 100m },
            });
        Assert.Equal(HttpStatusCode.BadRequest, crossTeamShare.StatusCode);
        Assert.Contains("أعضاء فريقه فقط", await crossTeamShare.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_team_leader_cannot_edit_or_delete_his_teams_trainees()
    {
        var admin = await ClientAsAsync("admin");
        var leader = await CreateUserAsync(admin, "tl10", "قائد", TeamLeaderRole);
        await CreateUserAsync(admin, "cs13", "عضو", CsRole, leader.Id);
        var member = await LoginAsync("cs13");
        var course = await member.FirstCourseIdAsync();
        var t = (await (await member.RegisterTraineeAsync(course, null, 1000, 1000, name: "متدرب", phone: "01000000511"))
            .Content.ReadFromJsonAsync<TraineeDto>())!;

        var leaderClient = await LoginAsync("tl10");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await leaderClient.PutAsJsonAsync($"/api/trainees/{t.Id}", new { name = "محاولة تعديل" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await leaderClient.DeleteAsync($"/api/trainees/{t.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await leaderClient.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw",
                new { stance = "x", refundAmount = 0m })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await leaderClient.PostAsJsonAsync($"/api/trainees/{t.Id}/postpone",
                new { reason = "x", stance = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_team_leader_has_no_access_to_admin_areas()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "tl11", "قائد", TeamLeaderRole);
        var leaderClient = await LoginAsync("tl11");

        Assert.Equal(HttpStatusCode.Forbidden, (await leaderClient.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leaderClient.GetAsync("/api/expenses")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leaderClient.GetAsync("/api/commissions/pending")).StatusCode);
    }
}
