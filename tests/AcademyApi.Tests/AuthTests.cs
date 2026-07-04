using System.Net;
using System.Net.Http.Json;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class AuthTests : IntegrationTestBase
{
    [Theory]
    [InlineData("admin", "admin123", "Admin")]
    [InlineData("ceo", "ceo123", "Ceo")]
    [InlineData("manager", "manager123", "Manager")]
    [InlineData("marketing", "marketing123", "Marketing")]
    [InlineData("cs", "cs123", "Cs")]
    public async Task Login_succeeds_for_each_role(string user, string pass, string expectedRole)
    {
        var res = await Factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { username = user, password = pass });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<TestAuth.LoginResponse>();
        Assert.False(string.IsNullOrWhiteSpace(body!.Token));
        Assert.Equal(expectedRole, body.Role);
    }

    [Fact]
    public async Task Login_with_wrong_password_returns_401()
    {
        var res = await Factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { username = "admin", password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Login_with_unknown_user_returns_401()
    {
        var res = await Factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { username = "ghost", password = "x" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Login_missing_fields_returns_400()
    {
        var res = await Factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { username = "", password = "" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
