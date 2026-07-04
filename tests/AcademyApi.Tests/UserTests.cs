using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Users;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class UserTests : IntegrationTestBase
{
    private static object NewUser(string username, int role = 0) =>
        new { username, fullName = "مستخدم اختبار", password = "secret1", role, phone = "0100" };

    [Fact]
    public async Task Admin_creates_user_then_it_appears_and_can_login()
    {
        var admin = await ClientAsAsync("admin");
        var uname = "u" + Guid.NewGuid().ToString("N")[..6];
        var create = await admin.PostAsJsonAsync("/api/users", NewUser(uname, role: 2)); // Manager
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var list = await admin.GetFromJsonAsync<List<UserDto>>("/api/users");
        Assert.Contains(list!, u => u.Username == uname && u.Role == "Manager");

        // the new user can authenticate
        var token = await Factory.LoginAsync(uname, "secret1");
        Assert.False(string.IsNullOrEmpty(token));
    }

    [Fact]
    public async Task Duplicate_username_is_conflict()
    {
        var admin = await ClientAsAsync("admin");
        var uname = "dup" + Guid.NewGuid().ToString("N")[..6];
        await admin.PostAsJsonAsync("/api/users", NewUser(uname));
        var second = await admin.PostAsJsonAsync("/api/users", NewUser(uname));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Short_password_is_rejected()
    {
        var admin = await ClientAsAsync("admin");
        var res = await admin.PostAsJsonAsync("/api/users", new { username = "x" + Guid.NewGuid().ToString("N")[..5], fullName = "X", password = "12", role = 0, phone = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Theory]
    [InlineData("manager")]
    [InlineData("marketing")]
    [InlineData("cs")]
    public async Task Non_admin_cannot_manage_users(string role)
    {
        var client = await ClientAsAsync(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/users", NewUser("z" + Guid.NewGuid().ToString("N")[..5]))).StatusCode);
    }

    [Fact]
    public async Task Admin_updates_role_and_password()
    {
        var admin = await ClientAsAsync("admin");
        var uname = "upd" + Guid.NewGuid().ToString("N")[..6];
        var created = await (await admin.PostAsJsonAsync("/api/users", NewUser(uname, role: 0))).Content.ReadFromJsonAsync<UserDto>();

        var upd = await admin.PutAsJsonAsync($"/api/users/{created!.Id}", new { role = 2, password = "newpass1" });
        upd.EnsureSuccessStatusCode();
        var dto = await upd.Content.ReadFromJsonAsync<UserDto>();
        Assert.Equal("Manager", dto!.Role);
        Assert.False(string.IsNullOrEmpty(await Factory.LoginAsync(uname, "newpass1"))); // new password works
    }

    [Fact]
    public async Task Admin_deletes_user_but_not_self_or_last_admin()
    {
        var admin = await ClientAsAsync("admin");
        var users = await admin.GetFromJsonAsync<List<UserDto>>("/api/users");
        var self = users!.First(u => u.Username == "admin");
        var aCeo = users!.First(u => u.Username == "ceo");

        // create + delete a plain user -> 204
        var created = await (await admin.PostAsJsonAsync("/api/users", NewUser("del" + Guid.NewGuid().ToString("N")[..6]))).Content.ReadFromJsonAsync<UserDto>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{created!.Id}")).StatusCode);

        // cannot delete self
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/users/{self.Id}")).StatusCode);

        // deleting one admin-level (ceo) is allowed because admin+ceo = 2; deleting both would be blocked
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{aCeo.Id}")).StatusCode);
        // now admin is the last admin-level -> cannot be deleted (also it's self, but the last-admin rule applies generally)
        var another = await ClientAsAsync("admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await another.DeleteAsync($"/api/users/{self.Id}")).StatusCode);
    }
}
