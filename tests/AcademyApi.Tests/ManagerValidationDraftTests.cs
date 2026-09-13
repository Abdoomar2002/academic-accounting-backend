using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AcademyApi.Domain;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Financials;
using AcademyApi.Infrastructure.Auth;
using AcademyApi.Infrastructure.Persistence;
using AcademyApi.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AcademyApi.Tests;

public class ManagerValidationDraftTests : IntegrationTestBase
{
    private static readonly string Today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");

    private async Task<TransferMethod> AssignMethodAsync(bool addSecondManager = false)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        var method = await db.TransferMethods.SingleAsync(t => t.Name == "CIB");
        var manager = await db.Users.Include(u => u.AssignedTransferMethods)
            .SingleAsync(u => u.Username == "manager");
        manager.AssignedTransferMethods.Add(method);
        if (addSecondManager)
        {
            var other = new AppUser
            {
                Username = "manager2",
                FullName = "Second manager",
                Role = Role.Manager,
                PasswordHash = PasswordHasher.Hash("manager2123")
            };
            other.AssignedTransferMethods.Add(method);
            db.Users.Add(other);
        }
        await db.SaveChangesAsync();
        return method;
    }

    private async Task<HttpClient> SecondManagerAsync()
    {
        var token = await Factory.LoginAsync("manager2", "manager2123");
        Assert.NotNull(token);
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Draft_is_shared_by_assigned_managers_but_does_not_approve_the_balance()
    {
        var method = await AssignMethodAsync(addSecondManager: true);
        var first = await ClientAsAsync("manager");
        var second = await SecondManagerAsync();
        var before = await first.GetFromJsonAsync<ManagerValidationDto>("/api/financials/manager-validation");
        var original = before!.Lines.Single(l => l.TransferMethodId == method.Id);
        Assert.Null(original.ActualBalance);

        (await first.PutAsJsonAsync("/api/financials/manager-validation/draft", new
        {
            fromDate = Today, toDate = Today, transferMethodId = method.Id, amount = (decimal?)500m
        })).EnsureSuccessStatusCode();

        var reloaded = await second.GetFromJsonAsync<ManagerValidationDto>("/api/financials/manager-validation");
        var line = reloaded!.Lines.Single(l => l.TransferMethodId == method.Id);
        Assert.Equal(500m, line.DraftBalance);
        Assert.Null(line.ActualBalance);
        Assert.Equal("pending", line.Status);

        var closing = await (await ClientAsAsync("admin"))
            .GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing");
        Assert.Null(closing!.Lines.Single(l => l.Method == method.Name).ActualBalance);
    }

    [Fact]
    public async Task Approval_clears_only_its_date_range_draft_and_persists_actual_balance()
    {
        var method = await AssignMethodAsync();
        var manager = await ClientAsAsync("manager");
        var yesterday = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)).ToString("yyyy-MM-dd");
        foreach (var from in new[] { Today, yesterday })
        {
            (await manager.PutAsJsonAsync("/api/financials/manager-validation/draft", new
            {
                fromDate = from, toDate = Today, transferMethodId = method.Id, amount = (decimal?)500m
            })).EnsureSuccessStatusCode();
        }

        (await manager.PutAsJsonAsync("/api/financials/daily-closing/actual", new
        {
            date = Today, fromDate = Today, methodName = method.Name, amount = (decimal?)1000m
        })).EnsureSuccessStatusCode();

        var sameDay = await manager.GetFromJsonAsync<ManagerValidationDto>("/api/financials/manager-validation");
        var sameLine = sameDay!.Lines.Single(l => l.TransferMethodId == method.Id);
        Assert.Null(sameLine.DraftBalance);
        Assert.Equal(1000m, sameLine.ActualBalance);

        var longer = await manager.GetFromJsonAsync<ManagerValidationDto>(
            $"/api/financials/manager-validation?fromDate={yesterday}&toDate={Today}");
        Assert.Equal(500m, longer!.Lines.Single(l => l.TransferMethodId == method.Id).DraftBalance);
    }

    [Fact]
    public async Task Draft_write_requires_a_manager_assigned_to_the_method()
    {
        var method = await AssignMethodAsync();
        var admin = await ClientAsAsync("admin");
        var unassigned = await ClientAsAsync("marketing");
        var payload = new { fromDate = Today, toDate = Today, transferMethodId = method.Id, amount = (decimal?)500m };

        Assert.Equal(HttpStatusCode.Forbidden,
            (await admin.PutAsJsonAsync("/api/financials/manager-validation/draft", payload)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await unassigned.PutAsJsonAsync("/api/financials/manager-validation/draft", payload)).StatusCode);

        var otherMethod = await admin.FirstTransferMethodAsync();
        if (otherMethod.Id == method.Id)
            otherMethod = (await admin.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!
                .First(t => t.Id != method.Id);
        var manager = await ClientAsAsync("manager");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await manager.PutAsJsonAsync("/api/financials/manager-validation/draft", new
            {
                fromDate = Today, toDate = Today, transferMethodId = otherMethod.Id, amount = (decimal?)500m
            })).StatusCode);
    }

    [Fact]
    public async Task Clearing_shared_draft_removes_it_without_changing_official_balance()
    {
        var method = await AssignMethodAsync();
        var manager = await ClientAsAsync("manager");
        var path = "/api/financials/manager-validation/draft";
        (await manager.PutAsJsonAsync(path, new
        {
            fromDate = Today, toDate = Today, transferMethodId = method.Id, amount = (decimal?)0m
        })).EnsureSuccessStatusCode();
        var entered = await manager.GetFromJsonAsync<ManagerValidationDto>("/api/financials/manager-validation");
        Assert.Equal(0m, entered!.Lines.Single(l => l.TransferMethodId == method.Id).DraftBalance);

        (await manager.PutAsJsonAsync(path, new
        {
            fromDate = Today, toDate = Today, transferMethodId = method.Id, amount = (decimal?)null
        })).EnsureSuccessStatusCode();
        var cleared = await manager.GetFromJsonAsync<ManagerValidationDto>("/api/financials/manager-validation");
        var line = cleared!.Lines.Single(l => l.TransferMethodId == method.Id);
        Assert.Null(line.DraftBalance);
        Assert.Null(line.ActualBalance);
    }

    [Fact]
    public async Task Missing_draft_dates_use_the_same_today_range_as_default_get()
    {
        var method = await AssignMethodAsync();
        var manager = await ClientAsAsync("manager");
        (await manager.PutAsJsonAsync("/api/financials/manager-validation/draft", new
        {
            fromDate = (string?)null,
            toDate = (string?)null,
            transferMethodId = method.Id,
            amount = (decimal?)500m
        })).EnsureSuccessStatusCode();

        var validation = await manager.GetFromJsonAsync<ManagerValidationDto>(
            "/api/financials/manager-validation");
        Assert.Equal(500m, validation!.Lines.Single(l => l.TransferMethodId == method.Id).DraftBalance);

        (await manager.PutAsJsonAsync("/api/financials/daily-closing/actual", new
        {
            date = Today, fromDate = Today, methodName = method.Name, amount = (decimal?)1000m
        })).EnsureSuccessStatusCode();
        var approved = await manager.GetFromJsonAsync<ManagerValidationDto>(
            "/api/financials/manager-validation");
        var line = approved!.Lines.Single(l => l.TransferMethodId == method.Id);
        Assert.Null(line.DraftBalance);
        Assert.Equal(1000m, line.ActualBalance);
    }
}
