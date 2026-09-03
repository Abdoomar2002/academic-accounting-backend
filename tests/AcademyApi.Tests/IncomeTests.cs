using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Incomes;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class IncomeTests : IntegrationTestBase
{
    [Fact]
    public async Task Manager_can_list_and_add_income_using_a_transfer_method()
    {
        var manager = await ClientAsAsync("manager");
        var method = (await manager.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First();

        var created = await manager.PostAsJsonAsync("/api/incomes", new
        {
            type = "أخرى", description = "Manager income", amount = 250m, currency = 0,
            transferMethodId = method.Id, accountName = "forged account name", date = "2026-09-02",
        });
        created.EnsureSuccessStatusCode();
        Assert.Equal(method.Name, (await created.Content.ReadFromJsonAsync<IncomeDto>())!.AccountName);

        var listed = await manager.GetAsync("/api/incomes");
        listed.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Manager_cannot_add_income_without_a_real_transfer_method()
    {
        var manager = await ClientAsAsync("manager");
        var response = await manager.PostAsJsonAsync("/api/incomes", new
        {
            type = "أخرى", amount = 250m, currency = 0, accountName = "arbitrary account", date = "2026-09-02",
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Manager_still_cannot_delete_income()
    {
        var manager = await ClientAsAsync("manager");
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.DeleteAsync($"/api/incomes/{Guid.NewGuid()}")) .StatusCode);
    }
}
