using System.Net;
using System.Net.Http.Json;
using AcademyApi.Common;
using AcademyApi.Features.Commissions;
using AcademyApi.Features.Incentives;
using AcademyApi.Features.Trainees;
using AcademyApi.Features.Users;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// The salaried customer-service package: a fixed 3000 per period plus a per-booking fee that
/// depends on the lead source — 80 for walk-in/ads/referrals, 30 for leads from the page.
/// </summary>
public class SalariedCsTests : IntegrationTestBase
{
    private const int SalariedCsRole = 6;
    private const int CsRole = 0;

    private const int Normal = 0;
    private const int Ads = 1;
    private const int Page = 2;
    private const int Referrals = 3;

    private static async Task<UserDto> CreateUserAsync(HttpClient admin, string username, string fullName, int role,
        decimal monthlySalary = 0m)
    {
        var res = await admin.PostAsJsonAsync("/api/users",
            new { username, fullName, password = "pass1234", role, monthlySalary });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<UserDto>())!;
    }

    private async Task<HttpClient> LoginAsync(string username)
    {
        var token = await Factory.LoginAsync(username, "pass1234")
                    ?? throw new InvalidOperationException($"login failed for {username}");
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<TraineeDto> RegisterAsync(HttpClient c, string name, string phone, int leadSource)
    {
        var course = await c.FirstCourseIdAsync();
        var res = await c.PostAsJsonAsync("/api/trainees", new
        {
            name, phone1 = phone, courseId = course, currency = 0,
            totalPrice = 1000m, paidAmount = 1000m, marketerName = "اختبار", leadSource,
        });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    private static async Task<UserIncentiveDto> RowAsync(HttpClient admin, string username)
    {
        var board = (await admin.GetFromJsonAsync<List<UserIncentiveDto>>("/api/incentives/leaderboard"))!;
        return board.Single(r => r.Username == username);
    }

    // ── Lead source is recorded ──

    [Theory]
    [InlineData(Normal, "Normal")]
    [InlineData(Ads, "Ads")]
    [InlineData(Page, "Page")]
    [InlineData(Referrals, "Referrals")]
    public async Task The_lead_source_is_stored_on_the_booking(int source, string expected)
    {
        var admin = await ClientAsAsync("admin");
        var t = await RegisterAsync(admin, "متدرب مصدر", "01000000701", source);
        Assert.Equal(expected, t.LeadSource);
    }

    [Fact]
    public async Task Lead_source_defaults_to_normal_when_not_sent()
    {
        var admin = await ClientAsAsync("admin");
        var course = await admin.FirstCourseIdAsync();
        var t = (await (await admin.RegisterTraineeAsync(course, null, 1000, 1000, phone: "01000000702"))
            .Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal("Normal", t.LeadSource);
    }

    // ── The salaried package's per-booking fee ──

    [Theory]
    [InlineData(Normal, 80)]
    [InlineData(Ads, 80)]
    [InlineData(Page, 30)]
    [InlineData(Referrals, 80)]
    public async Task Salaried_cs_earns_standard_fee_except_for_page_leads(int source, decimal expectedFee)
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "sal1", "خدمة براتب", SalariedCsRole);
        var sal = await LoginAsync("sal1");
        await RegisterAsync(sal, "متدرب", "01000000703", source);

        var row = await RowAsync(admin, "sal1");
        Assert.Equal(expectedFee, row.BaseSalary);
    }

    [Fact]
    public async Task Mixed_lead_sources_add_up_per_booking()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "sal2", "خدمة براتب", SalariedCsRole);
        var sal = await LoginAsync("sal2");
        await RegisterAsync(sal, "من الإعلانات", "01000000704", Ads);    // 80
        await RegisterAsync(sal, "من الصفحة", "01000000705", Page);      // 30
        await RegisterAsync(sal, "عادي", "01000000706", Normal);         // 80

        var row = await RowAsync(admin, "sal2");
        Assert.Equal(190m, row.BaseSalary);
        Assert.Equal(3m, row.BookingCount);
    }

    [Fact]
    public async Task A_normal_cs_is_unaffected_by_the_lead_source()
    {
        // the reduced page rate belongs to the salaried package only
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "cs20", "خدمة عادية", CsRole);
        var cs = await LoginAsync("cs20");
        await RegisterAsync(cs, "متدرب من الصفحة", "01000000707", Page);

        var row = await RowAsync(admin, "cs20");
        Assert.Equal(IncentiveRules.BookingFee, row.BaseSalary); // still 80
        Assert.Equal(0m, row.FixedSalary);                       // and no salary
    }

    [Fact]
    public async Task Salaried_cs_sees_only_their_own_or_shared_trainees()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "sal-scope", "خدمة براتب محدودة", SalariedCsRole);
        var salaried = await LoginAsync("sal-scope");

        var own = await RegisterAsync(salaried, "متدرب الخدمة براتب", "01000000720", Normal);
        var outside = await RegisterAsync(admin, "متدرب مستخدم آخر", "01000000721", Normal);

        var visible = (await salaried.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=all"))!;
        Assert.Contains(visible, t => t.Id == own.Id);
        Assert.DoesNotContain(visible, t => t.Id == outside.Id);
        Assert.Equal(HttpStatusCode.OK, (await salaried.GetAsync($"/api/trainees/{own.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await salaried.GetAsync($"/api/trainees/{outside.Id}")).StatusCode);
    }

    // ── The fixed salary ──

    [Fact]
    public async Task A_configured_salary_is_owed_even_with_no_bookings()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "sal3", "براتب فقط", SalariedCsRole, monthlySalary: 3000m);

        var row = await RowAsync(admin, "sal3");
        Assert.Equal(0m, row.BookingCount);
        Assert.Equal(0m, row.BaseSalary);
        Assert.Equal(3000m, row.FixedSalary);
        Assert.Equal(3000m, row.TotalSalary); // the salary alone
    }

    [Fact]
    public async Task The_total_is_the_salary_plus_the_booking_fees()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "sal4", "براتب وعمولة", SalariedCsRole, monthlySalary: 3000m);
        var sal = await LoginAsync("sal4");
        await RegisterAsync(sal, "من الصفحة", "01000000708", Page);   // 30
        await RegisterAsync(sal, "من الإعلانات", "01000000709", Ads); // 80

        var row = await RowAsync(admin, "sal4");
        Assert.Equal(3000m, row.FixedSalary);
        Assert.Equal(110m, row.BaseSalary);
        Assert.Equal(3000m + 110m + row.BonusAmount, row.TotalSalary);
    }

    [Fact]
    public async Task No_salary_is_owed_unless_one_was_configured()
    {
        // the salary is per-user now, not implied by the role
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "sal6", "بدون راتب", SalariedCsRole);
        Assert.Equal(0m, (await RowAsync(admin, "sal6")).FixedSalary);
    }

    // ── It flows into the payout run ──

    [Fact]
    public async Task The_salary_and_page_fee_are_included_when_commissions_are_paid()
    {
        var admin = await ClientAsAsync("admin");
        await CreateUserAsync(admin, "sal5", "براتب للتصفية", SalariedCsRole, monthlySalary: 3000m);
        var sal = await LoginAsync("sal5");
        await RegisterAsync(sal, "من الصفحة", "01000000710", Page); // 30 fee + 3000 salary

        var pending = (await admin.GetFromJsonAsync<PendingCommissionDto>("/api/commissions/pending"))!;
        var payout = pending.Payouts.Single(p => p.UserName == "براتب للتصفية");
        Assert.Equal(30m, payout.Commission);
        Assert.Equal(3000m, payout.Salary);
        Assert.Equal(3030m, payout.Amount);
    }
}
