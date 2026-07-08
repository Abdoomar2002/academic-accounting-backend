using System.Collections.Concurrent;
using System.Net.Http.Json;
using AcademyApi.Tests.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// The realtime layer: every successful mutating /api request broadcasts dataChanged(topic) on
/// /hubs/academy so all open dashboards refresh. Reads, failed requests, and anonymous
/// connections must stay silent. Runs over the in-proc TestServer (long-polling transport —
/// TestServer has no real socket, so WebSockets are unavailable there).
/// </summary>
public class RealtimeTests : IntegrationTestBase
{
    private async Task<HubConnection> ConnectAsync(string? token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(Factory.Server.BaseAddress, "hubs/academy"), o =>
            {
                o.HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                if (token is not null) o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        await connection.StartAsync();
        return connection;
    }

    [Fact]
    public async Task Hub_rejects_anonymous_connections()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(token: null));
    }

    [Fact]
    public async Task Successful_mutation_broadcasts_topic_action_and_actor()
    {
        var token = await Factory.LoginAsync("admin", "admin123");
        await using var connection = await ConnectAsync(token);

        var received = new TaskCompletionSource<(string action, string actorId, string actorName)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<string, string, string, string>("dataChanged", (topic, action, actorId, actorName) =>
        {
            if (topic == "trainees") received.TrySetResult((action, actorId, actorName));
        });

        var c = await ClientAsAsync("manager"); // a DIFFERENT session performs the mutation
        var course = await c.FirstCourseIdAsync();
        (await c.RegisterTraineeAsync(course, null, 5000, 5000)).EnsureSuccessStatusCode();

        var (action, actorId, actorName) = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("create", action);
        Assert.False(string.IsNullOrEmpty(actorId)); // lets clients skip self-notifications
        Assert.Equal("الإداري", actorName);          // seeded manager full name — credited in the UI
    }

    [Fact]
    public async Task Withdraw_broadcasts_its_specific_action_verb()
    {
        var token = await Factory.LoginAsync("admin", "admin123");
        await using var connection = await ConnectAsync(token);

        var actions = new ConcurrentQueue<string>();
        var withdrawSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<string, string, string, string>("dataChanged", (topic, action, _, _) =>
        {
            if (topic != "trainees") return;
            actions.Enqueue(action);
            if (action == "withdraw") withdrawSeen.TrySetResult(true);
        });

        var c = await ClientAsAsync("admin");
        var course = await c.FirstCourseIdAsync();
        var method = await c.FirstTransferMethodAsync();
        var t = (await (await c.RegisterTraineeAsync(course, null, 5000, 5000, transferMethodId: method.Id))
            .Content.ReadFromJsonAsync<Features.Trainees.TraineeDto>())!;
        (await c.PostAsJsonAsync($"/api/trainees/{t.Id}/withdraw",
            new { stance = "انسحب", refundAmount = 1000m, refundMethodId = (Guid?)method.Id })).EnsureSuccessStatusCode();

        await withdrawSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new[] { "create", "withdraw" }, actions.ToArray());
    }

    [Fact]
    public async Task Reads_and_failed_mutations_broadcast_nothing()
    {
        var token = await Factory.LoginAsync("admin", "admin123");
        await using var connection = await ConnectAsync(token);

        var topics = new ConcurrentQueue<string>();
        var expensesSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<string, string, string, string>("dataChanged", (t, _, _, _) =>
        {
            topics.Enqueue(t);
            if (t == "expenses") expensesSeen.TrySetResult(true);
        });

        var c = await ClientAsAsync("admin");
        // a read …
        (await c.GetAsync("/api/trainees")).EnsureSuccessStatusCode();
        // … and a failed mutation (missing required fields → 400)
        var bad = await c.PostAsJsonAsync("/api/trainees", new { name = "", phone1 = "" });
        Assert.False(bad.IsSuccessStatusCode);

        // then one valid mutation as a sentinel: events are ordered per connection, so once it
        // arrives we know nothing was broadcast for the read or the failed POST before it
        (await c.PostAsJsonAsync("/api/expenses",
            new { type = "قرطاسية", amount = 50m, currency = 0, accountName = "كاش", date = "2026-07-05" }))
            .EnsureSuccessStatusCode();

        await expensesSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var all = topics.ToArray();
        Assert.Single(all);
        Assert.Equal("expenses", all[0]);
    }

    [Fact]
    public async Task Login_does_not_broadcast()
    {
        var token = await Factory.LoginAsync("admin", "admin123");
        await using var connection = await ConnectAsync(token);

        var topics = new ConcurrentQueue<string>();
        var sentinel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<string, string, string, string>("dataChanged", (t, _, _, _) =>
        {
            topics.Enqueue(t);
            if (t == "expenses") sentinel.TrySetResult(true);
        });

        // logging in is a successful POST under /api but must not ping the dashboards
        await Factory.LoginAsync("manager", "manager123");

        var c = await ClientAsAsync("admin");
        (await c.PostAsJsonAsync("/api/expenses",
            new { type = "قرطاسية", amount = 25m, currency = 0, accountName = "كاش", date = "2026-07-05" }))
            .EnsureSuccessStatusCode();

        await sentinel.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.DoesNotContain("auth", topics.ToArray());
    }
}
