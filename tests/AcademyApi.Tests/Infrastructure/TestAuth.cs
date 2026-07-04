using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AcademyApi.Tests.Infrastructure;

/// <summary>Seeded credentials per role + helpers to obtain an authenticated client.</summary>
public static class TestAuth
{
    public static readonly string[] AllRoles = ["admin", "ceo", "manager", "marketing", "cs"];

    public static (string user, string pass) Creds(string role) => role switch
    {
        "admin" => ("admin", "admin123"),
        "ceo" => ("ceo", "ceo123"),
        "manager" => ("manager", "manager123"),
        "marketing" => ("marketing", "marketing123"),
        "cs" => ("cs", "cs123"),
        _ => throw new ArgumentException($"unknown role {role}", nameof(role)),
    };

    public static async Task<string?> LoginAsync(this WebApplicationFactory<Program> f, string user, string pass)
    {
        var client = f.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/login", new { username = user, password = pass });
        if (!res.IsSuccessStatusCode) return null;
        var body = await res.Content.ReadFromJsonAsync<LoginResponse>();
        return body?.Token;
    }

    public static async Task<HttpClient> ClientAsAsync(this WebApplicationFactory<Program> f, string role)
    {
        var (user, pass) = Creds(role);
        var token = await f.LoginAsync(user, pass) ?? throw new InvalidOperationException($"login failed for {role}");
        var client = f.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public record LoginResponse(string Token, DateTime ExpiresAt, string Username, string FullName, string Role);
}
