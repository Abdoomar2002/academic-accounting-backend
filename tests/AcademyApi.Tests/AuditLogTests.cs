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
/// The developer audit trail: every mutating request leaves an AuditLogs row (who / role /
/// action / payload / status), reads and logins leave none, and passwords never reach the log.
/// </summary>
public class AuditLogTests : IntegrationTestBase
{
    private async Task<List<AuditLog>> AuditRowsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        return await db.AuditLogs.OrderBy(a => a.Timestamp).ToListAsync();
    }

    [Fact]
    public async Task Mutations_are_audited_with_actor_role_action_and_payload()
    {
        var manager = await ClientAsAsync("manager");
        var course = await manager.FirstCourseIdAsync();
        (await manager.RegisterTraineeAsync(course, null, 1000, 1000, name: "متدرب مُدقّق")).EnsureSuccessStatusCode();

        var rows = await AuditRowsAsync();
        var row = Assert.Single(rows, r => r.Section == "trainees" && r.Action == "create");
        Assert.Equal("manager", row.Username);
        Assert.Equal("الإداري", row.FullName);
        Assert.Equal("Manager", row.Role);
        Assert.Equal(201, row.StatusCode);
        // the request body is preserved for forensics (JSON may hold Arabic as \uXXXX escapes)
        using var payload = System.Text.Json.JsonDocument.Parse(row.Payload!);
        Assert.Equal("متدرب مُدقّق", payload.RootElement.GetProperty("name").GetString());
        Assert.Contains("الإداري", row.Description);
    }

    [Fact]
    public async Task Specific_actions_like_withdraw_are_recorded_by_name()
    {
        var admin = await ClientAsAsync("admin");
        var course = await admin.FirstCourseIdAsync();
        var method = await admin.FirstTransferMethodAsync();
        var t = (await (await admin.RegisterTraineeAsync(course, null, 1000, 1000, transferMethodId: method.Id))
            .Content.ReadFromJsonAsync<TraineeDto>())!;
        (await admin.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw",
            new { stance = "اختبار", refundAmount = 500m, refundMethodId = (Guid?)method.Id })).EnsureSuccessStatusCode();

        var rows = await AuditRowsAsync();
        var withdraw = Assert.Single(rows, r => r.Action == "withdraw");
        Assert.Equal("trainees", withdraw.Section);
        Assert.Equal(200, withdraw.StatusCode);
        Assert.Contains("500", withdraw.Payload); // the refund amount is visible in the trail
    }

    [Fact]
    public async Task Reads_and_logins_are_not_audited()
    {
        var admin = await ClientAsAsync("admin"); // performs POST /api/auth/login internally
        (await admin.GetAsync("/api/trainees")).EnsureSuccessStatusCode();
        (await admin.GetAsync("/api/expenses")).EnsureSuccessStatusCode();

        var rows = await AuditRowsAsync();
        Assert.Empty(rows); // no GETs, and never the login (credentials stay out of the trail)
    }

    [Fact]
    public async Task Failed_mutations_are_audited_with_their_status()
    {
        var admin = await ClientAsAsync("admin");
        var bad = await admin.PostAsJsonAsync("/api/trainees", new { name = "", phone1 = "" });
        Assert.False(bad.IsSuccessStatusCode);

        var rows = await AuditRowsAsync();
        var row = Assert.Single(rows, r => r.Section == "trainees");
        Assert.Equal(400, row.StatusCode); // the failed attempt itself is part of the trail
    }

    [Fact]
    public async Task Passwords_in_payloads_are_redacted()
    {
        var admin = await ClientAsAsync("admin");
        (await admin.PostAsJsonAsync("/api/users",
            new { username = "audittest", fullName = "اختبار التدقيق", password = "SuperSecret99", role = 0 }))
            .EnsureSuccessStatusCode();

        var rows = await AuditRowsAsync();
        var row = Assert.Single(rows, r => r.Section == "users" && r.Action == "create");
        Assert.DoesNotContain("SuperSecret99", row.Payload);
        Assert.Contains("***", row.Payload);
        Assert.Contains("audittest", row.Payload); // everything except the secret stays visible
    }
}
