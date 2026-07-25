using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class CatalogEditTests : IntegrationTestBase
{
    [Fact]
    public async Task Group_can_be_edited_and_installments_replaced()
    {
        var mgr = await ClientAsAsync("manager");
        var course = await mgr.FirstCourseIdAsync();
        var created = await mgr.PostAsJsonAsync("/api/groups", new
        {
            courseId = course, name = "EditGrp", schedule = "السبت",
            installments = new[] { new { dueDateLabel = "1 أغسطس", amount = 1000m } },
        });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<GroupBrief>())!.Id;

        var put = await mgr.PutAsJsonAsync($"/api/groups/{id}", new
        {
            courseId = course, name = "EditGrp-2", schedule = "الأحد", lecturer = "د. أحمد",
            includesCert = true,
            installments = new[] { new { dueDateLabel = "5 سبتمبر", amount = 2000m } },
        });
        put.EnsureSuccessStatusCode();

        var groups = (await mgr.GetFromJsonAsync<List<GroupDto>>("/api/groups"))!;
        var g = groups.Single(x => x.Id == id);
        Assert.Equal("EditGrp-2", g.Name);
        Assert.Equal("الأحد", g.Schedule);
        Assert.True(g.IncludesCert);
        Assert.Equal("5 سبتمبر", Assert.Single(g.Installments).DueDateLabel);
    }

    [Fact]
    public async Task Transfer_method_can_be_edited()
    {
        var mgr = await ClientAsAsync("admin"); // payment accounts are admin-managed
        var create = await mgr.PostAsJsonAsync("/api/transfer-methods", new { name = "EditPay", type = "كاش", category = 2 });
        var id = (await create.Content.ReadFromJsonAsync<TransferMethodDto>())!.Id;

        var put = await mgr.PutAsJsonAsync($"/api/transfer-methods/{id}", new { name = "EditPay-2", type = "حساب بنكي", category = 1 });
        put.EnsureSuccessStatusCode();

        var list = (await mgr.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!;
        var t = list.Single(x => x.Id == id);
        Assert.Equal("EditPay-2", t.Name);
        Assert.Equal("حساب بنكي", t.Type);
    }

    [Fact]
    public async Task Group_edit_is_blocked_for_cs()
    {
        var cs = await ClientAsAsync("cs");
        var res = await cs.PutAsJsonAsync($"/api/groups/{Guid.NewGuid()}", new { name = "x" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    private record GroupBrief(Guid Id);
}
