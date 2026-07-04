using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Marketing;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class LeadVerificationTests : IntegrationTestBase
{
    [Fact]
    public async Task Matches_registered_phone_and_misses_unknown()
    {
        // register a trainee with a known phone
        var reg = await ClientAsAsync("manager");
        var (course, group) = (await reg.FirstCourseIdAsync(), await reg.FirstGroupIdAsync());
        (await reg.RegisterTraineeAsync(course, group, 5000, 5000, phone: "01055544433", name: "ليلى")).EnsureSuccessStatusCode();

        var mkt = await ClientAsAsync("marketing");
        var res = await mkt.PostAsJsonAsync("/api/marketing/verify-leads",
            new { phones = new[] { "01055544433", "01099999999" } });
        res.EnsureSuccessStatusCode();

        var body = (await res.Content.ReadFromJsonAsync<VerifyLeadsResponse>())!;
        Assert.Equal(2, body.Total);
        Assert.Equal(1, body.Matched);
        Assert.Equal(1, body.Missed);
        Assert.Equal(50.0, body.ConversionRate);
        Assert.Contains(body.Results, r => r.Phone == "01055544433" && r.Matched && r.TraineeName == "ليلى");
        Assert.Contains(body.Results, r => r.Phone == "01099999999" && !r.Matched);
    }

    [Fact]
    public async Task Empty_phone_list_is_400()
    {
        var mkt = await ClientAsAsync("marketing");
        var res = await mkt.PostAsJsonAsync("/api/marketing/verify-leads", new { phones = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
