using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Settings;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class SettingsTests : IntegrationTestBase
{
    [Fact]
    public async Task Admin_sets_branding_then_anyone_can_read_it()
    {
        var admin = await ClientAsAsync("admin");
        var json = "{\"academyName\":\"أكاديمية النخبة\"}";
        (await admin.PutAsJsonAsync("/api/settings/branding", new { value = json })).EnsureSuccessStatusCode();

        var cs = await ClientAsAsync("cs");
        var got = (await cs.GetFromJsonAsync<SettingDto>("/api/settings/branding"))!;
        Assert.Equal(json, got.Value);
    }

    [Fact]
    public async Task Unknown_setting_returns_empty_value()
    {
        var c = await ClientAsAsync("cs");
        var got = (await c.GetFromJsonAsync<SettingDto>("/api/settings/does-not-exist"))!;
        Assert.Equal("", got.Value);
    }

    [Fact]
    public async Task Non_admin_cannot_write_settings()
    {
        var cs = await ClientAsAsync("cs");
        var res = await cs.PutAsJsonAsync("/api/settings/branding", new { value = "x" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
