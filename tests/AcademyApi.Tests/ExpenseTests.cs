using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Expenses;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

public class ExpenseTests : IntegrationTestBase
{
    private static readonly string Today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Add_expense_then_it_appears_in_admin_list()
    {
        var mgr = await ClientAsAsync("manager");
        var add = await mgr.PostAsJsonAsync("/api/expenses",
            new { type = "إيجار", description = "مكتب", amount = 1500m, currency = 0, transferMethodId = (Guid?)null, accountName = "CIB", date = Today });
        Assert.Equal(HttpStatusCode.Created, add.StatusCode);

        var admin = await ClientAsAsync("admin");
        var list = await admin.GetFromJsonAsync<List<ExpenseDto>>("/api/expenses");
        Assert.Contains(list!, e => e.Type == "إيجار" && e.Amount == 1500m);
    }

    [Fact]
    public async Task Add_expense_missing_fields_is_400()
    {
        var mgr = await ClientAsAsync("manager");
        var res = await mgr.PostAsJsonAsync("/api/expenses", new { type = "", amount = 0m, accountName = "" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
