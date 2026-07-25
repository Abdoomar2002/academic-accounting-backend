using System.Net;
using System.Net.Http.Json;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>RBAC matrix — every protected endpoint exercised by every role.</summary>
public class AuthorizationTests : IntegrationTestBase
{
    private static void AssertAccess(HttpResponseMessage res, bool allowed)
    {
        Assert.NotEqual(HttpStatusCode.Unauthorized, res.StatusCode); // authenticated in all these cases
        if (allowed)
            Assert.NotEqual(HttpStatusCode.Forbidden, res.StatusCode); // role passed authorization
        else
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode); // role rejected by authorization
    }

    [Fact]
    public async Task Unauthenticated_request_to_protected_endpoint_is_401()
    {
        var res = await Factory.CreateClient().GetAsync("/api/financials/daily-closing");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    // ── admin / ceo only ──
    [Theory]
    [InlineData("admin", true)]
    [InlineData("ceo", true)]
    [InlineData("manager", false)]
    [InlineData("marketing", false)]
    [InlineData("cs", false)]
    public async Task DailyClosing_is_admin_only(string role, bool allowed) =>
        AssertAccess(await (await ClientAsAsync(role)).GetAsync("/api/financials/daily-closing"), allowed);

    [Theory]
    [InlineData("admin", true)]
    [InlineData("ceo", true)]
    [InlineData("manager", false)]
    [InlineData("marketing", false)]
    [InlineData("cs", false)]
    public async Task ListExpenses_is_admin_only(string role, bool allowed) =>
        AssertAccess(await (await ClientAsAsync(role)).GetAsync("/api/expenses"), allowed);

    // Courses carry the official prices and are managed only from the admin-only لوحة الإدارة,
    // so the API must be admin-level too (a manager must not create them via the API or an import).
    [Theory]
    [InlineData("admin", true)]
    [InlineData("ceo", true)]
    [InlineData("manager", false)]
    [InlineData("marketing", false)]
    [InlineData("cs", false)]
    public async Task CreateCourse_is_admin_only(string role, bool allowed)
    {
        var client = await ClientAsAsync(role);
        var res = await client.PostAsJsonAsync("/api/courses", new { name = $"c-{role}-{Guid.NewGuid():N}", priceEgp = 1000, priceUsd = 50 });
        AssertAccess(res, allowed);
    }

    // Payment accounts drive the whole financial reconciliation — admin-level, and never
    // creatable as a side effect of a spreadsheet import.
    [Theory]
    [InlineData("admin", true)]
    [InlineData("ceo", true)]
    [InlineData("manager", false)]
    [InlineData("marketing", false)]
    [InlineData("cs", false)]
    public async Task CreateTransferMethod_is_admin_only(string role, bool allowed)
    {
        var client = await ClientAsAsync(role);
        var res = await client.PostAsJsonAsync("/api/transfer-methods",
            new { name = $"m-{role}-{Guid.NewGuid():N}", type = "كاش", category = 2 });
        AssertAccess(res, allowed);
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("ceo", true)]
    [InlineData("manager", true)]
    [InlineData("marketing", false)]
    [InlineData("cs", false)]
    public async Task PostponeTrainee_is_manager_plus(string role, bool allowed)
    {
        var client = await ClientAsAsync(role);
        // authorization runs before the handler; allowed roles reach a 404 (booking not found), not 403
        var res = await client.PostAsJsonAsync($"/api/trainees/{Guid.NewGuid()}/postpone", new { reason = "x", stance = "y" });
        AssertAccess(res, allowed);
    }

    // ── marketing / admin / ceo ──
    [Theory]
    [InlineData("admin", true)]
    [InlineData("ceo", true)]
    [InlineData("marketing", true)]
    [InlineData("manager", false)]
    [InlineData("cs", false)]
    public async Task VerifyLeads_is_marketing_plus(string role, bool allowed)
    {
        var client = await ClientAsAsync(role);
        var res = await client.PostAsJsonAsync("/api/marketing/verify-leads", new { phones = new[] { "01000000000" } });
        AssertAccess(res, allowed);
    }

    // ── any authenticated user ──
    [Theory]
    [InlineData("admin")]
    [InlineData("ceo")]
    [InlineData("manager")]
    [InlineData("marketing")]
    [InlineData("cs")]
    public async Task RegisterTrainee_allowed_for_any_user(string role)
    {
        var client = await ClientAsAsync(role);
        var res = await client.PostAsJsonAsync("/api/trainees", new { }); // empty body -> 400 (validation), never 403
        Assert.NotEqual(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("ceo")]
    [InlineData("manager")]
    [InlineData("marketing")]
    [InlineData("cs")]
    public async Task ListCourses_allowed_for_any_user(string role)
    {
        var client = await ClientAsAsync(role);
        var res = await client.GetAsync("/api/courses");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
}
