using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class CatalogTests : IntegrationTestBase
{
    [Fact]
    public async Task Create_course_then_it_appears_in_list()
    {
        var c = await ClientAsAsync("admin"); // courses are admin-managed
        var name = "كورس-" + Guid.NewGuid().ToString("N")[..6];
        (await c.PostAsJsonAsync("/api/courses", new { name, priceEgp = 3000, priceUsd = 80 })).EnsureSuccessStatusCode();

        var list = await c.GetFromJsonAsync<List<CourseDto>>("/api/courses");
        Assert.Contains(list!, x => x.Name == name);
    }

    [Fact]
    public async Task Duplicate_course_name_is_conflict()
    {
        var c = await ClientAsAsync("admin");
        var name = "dup-" + Guid.NewGuid().ToString("N")[..6];
        (await c.PostAsJsonAsync("/api/courses", new { name, priceEgp = 1000 })).EnsureSuccessStatusCode();
        var second = await c.PostAsJsonAsync("/api/courses", new { name, priceEgp = 1000 });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Create_transfer_method()
    {
        var c = await ClientAsAsync("admin"); // payment accounts are admin-managed
        var res = await c.PostAsJsonAsync("/api/transfer-methods",
            new { name = "tm-" + Guid.NewGuid().ToString("N")[..6], type = "حساب بنكي", category = 1 }); // Bank
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    [Fact]
    public async Task Create_group_for_existing_course()
    {
        var c = await ClientAsAsync("manager");
        var courseId = await c.FirstCourseIdAsync();
        var res = await c.PostAsJsonAsync("/api/groups",
            new { courseId, name = "G-" + Guid.NewGuid().ToString("N")[..4], schedule = "السبت", includesCert = false });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    [Fact]
    public async Task Create_group_for_unknown_course_is_400()
    {
        var c = await ClientAsAsync("manager");
        var res = await c.PostAsJsonAsync("/api/groups", new { courseId = Guid.NewGuid(), name = "X", includesCert = false });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
