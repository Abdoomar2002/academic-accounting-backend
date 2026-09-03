using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Financials;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// The Excel batch import (upload → edit → validate → confirm) and the registration kind
/// (current / old group / recorded lectures) that is orthogonal to the lifecycle status.
/// </summary>
public class ImportAndRegistrationTypeTests : IntegrationTestBase
{
    private static object Row(string name, string phone, decimal amount, string course,
        string? group = null, string? transfer = null, string? cs = null) => new
        {
            name, phone, amount, courseName = course, groupName = group, transferName = transfer, csName = cs,
        };

    private static async Task<string> FirstCourseNameAsync(HttpClient c) =>
        (await c.GetFromJsonAsync<List<CourseDto>>("/api/courses"))!.First().Name;

    private static async Task<string> FirstMethodNameAsync(HttpClient c) =>
        (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First().Name;

    // ── Registration kind ──

    [Fact]
    public async Task Registration_defaults_to_current_kind()
    {
        var c = await ClientAsAsync("manager");
        var course = await c.FirstCourseIdAsync();
        var t = (await (await c.RegisterTraineeAsync(course, null, 1000, 1000)).Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal("Current", t.RegistrationType);
    }

    [Theory]
    [InlineData(1, "OldGroup")]
    [InlineData(2, "Recorded")]
    public async Task Registration_kind_is_stored_and_returned(int value, string expected)
    {
        var c = await ClientAsAsync("manager");
        var course = await c.FirstCourseIdAsync();
        var res = await c.PostAsJsonAsync("/api/trainees", new
        {
            name = "متدرب نوع", phone1 = "01000000123", courseId = course, currency = 0,
            totalPrice = 1000m, paidAmount = 1000m, marketerName = "اختبار", registrationType = value,
        });
        res.EnsureSuccessStatusCode();
        var t = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;
        Assert.Equal(expected, t.RegistrationType);
        Assert.Equal("Active", t.Status); // kind is independent of the lifecycle status
    }

    [Fact]
    public async Task Registration_kind_can_be_changed_on_update()
    {
        var c = await ClientAsAsync("manager");
        var course = await c.FirstCourseIdAsync();
        var t = (await (await c.RegisterTraineeAsync(course, null, 1000, 1000)).Content.ReadFromJsonAsync<TraineeDto>())!;
        var upd = await c.PutAsJsonAsync($"/api/trainees/{t.Id}", new { registrationType = 2 });
        upd.EnsureSuccessStatusCode();
        Assert.Equal("Recorded", (await upd.Content.ReadFromJsonAsync<TraineeDto>())!.RegistrationType);
    }

    // ── Import authorization: never a backdoor around the catalog permissions ──

    [Fact]
    public async Task Manager_import_cannot_introduce_a_new_payment_method()
    {
        var mgr = await ClientAsAsync("manager");
        var res = await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("متدرب", "01000000101", 4500m, await FirstCourseNameAsync(mgr), transfer: "كاش جديد تماماً") },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("لوحة الإدارة", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Admin_import_cannot_introduce_a_new_payment_method_either()
    {
        // accounts must be created deliberately from لوحة الإدارة, never as an invisible
        // side effect of a spreadsheet — not even for an admin
        var admin = await ClientAsAsync("admin");
        var res = await admin.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("متدرب", "01000000102", 4500m, await FirstCourseNameAsync(admin), transfer: "حساب مُختلق") },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Manager_import_cannot_introduce_a_new_course()
    {
        var mgr = await ClientAsAsync("manager");
        var res = await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("متدرب", "01000000103", 4500m, "كورس لم يعتمده المدير", transfer: await FirstMethodNameAsync(mgr)) },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Admin_import_may_create_a_course_and_group_it_is_allowed_to_create()
    {
        var admin = await ClientAsAsync("admin");
        var res = await admin.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("حامد ابراهيم", "249122884465", 4500m, "CMA Part2", "10", await FirstMethodNameAsync(admin), "سوزان") },
        });
        res.EnsureSuccessStatusCode();
        var result = (await res.Content.ReadFromJsonAsync<ImportTraineesResult>())!;
        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.CreatedCourses);
        Assert.Equal(1, result.CreatedGroups);
        Assert.Equal(0, result.CreatedMethods); // never, by design
    }

    [Fact]
    public async Task Manager_import_works_with_existing_catalog_entries()
    {
        var mgr = await ClientAsAsync("manager");
        var res = await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("متدرب مستورد", "01000000104", 1000m, await FirstCourseNameAsync(mgr), transfer: await FirstMethodNameAsync(mgr)) },
        });
        res.EnsureSuccessStatusCode();
        var result = (await res.Content.ReadFromJsonAsync<ImportTraineesResult>())!;
        Assert.Equal(1, result.Imported);
        Assert.Equal(0, result.CreatedCourses);
        Assert.Equal(0, result.CreatedMethods);
    }

    [Fact]
    public async Task Import_requires_manager_level_access()
    {
        var cs = await ClientAsAsync("cs");
        var res = await cs.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("ممنوع", "01000000105", 1000m, "دورة") },
        });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    // ── The dry-run validate endpoint ──

    [Fact]
    public async Task Validate_reports_issues_and_writes_nothing()
    {
        var mgr = await ClientAsAsync("manager");
        var res = await mgr.PostAsJsonAsync("/api/trainees/import/validate", new
        {
            rows = new[] { Row("", "01000000106", 1000m, await FirstCourseNameAsync(mgr), transfer: "كاش وهمي") },
        });
        res.EnsureSuccessStatusCode();
        var check = (await res.Content.ReadFromJsonAsync<ImportValidationResult>())!;
        Assert.False(check.Valid);
        Assert.Contains(check.Issues, i => i.Field == "name");
        Assert.Contains(check.Issues, i => i.Field == "transferName");

        // a dry run must not create anything
        var trainees = (await mgr.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
        Assert.DoesNotContain(trainees, t => t.Phone1 == "01000000106");
    }

    [Fact]
    public async Task Validate_passes_clean_rows_and_lists_what_would_be_created()
    {
        var admin = await ClientAsAsync("admin");
        var res = await admin.PostAsJsonAsync("/api/trainees/import/validate", new
        {
            rows = new[] { Row("متدرب سليم", "01000000107", 1000m, "كورس جديد للتحقق", "G9", await FirstMethodNameAsync(admin)) },
        });
        res.EnsureSuccessStatusCode();
        var check = (await res.Content.ReadFromJsonAsync<ImportValidationResult>())!;
        Assert.True(check.Valid);
        Assert.Equal(1, check.RowCount);
        Assert.Contains("كورس جديد للتحقق", check.CoursesToCreate);
        Assert.Contains(check.GroupsToCreate, g => g.Contains("G9"));
    }

    [Fact]
    public async Task Validate_warns_about_unmatched_cs_and_duplicates_without_blocking()
    {
        var mgr = await ClientAsAsync("manager");
        var course = await FirstCourseNameAsync(mgr);
        var method = await FirstMethodNameAsync(mgr);
        var res = await mgr.PostAsJsonAsync("/api/trainees/import/validate", new
        {
            rows = new[]
            {
                Row("أول", "01000000108", 1000m, course, transfer: method, cs: "سوزان"), // not a system user
                Row("ثانٍ", "01000000108", 1000m, course, transfer: method),             // duplicate phone+course
            },
        });
        res.EnsureSuccessStatusCode();
        var check = (await res.Content.ReadFromJsonAsync<ImportValidationResult>())!;
        Assert.True(check.Valid); // warnings never block the import
        Assert.Contains(check.Warnings, w => w.Field == "csName");
        Assert.Contains(check.Warnings, w => w.Message.Contains("مكرر"));
    }

    [Fact]
    public async Task Validate_requires_manager_level_access()
    {
        var cs = await ClientAsAsync("cs");
        var res = await cs.PostAsJsonAsync("/api/trainees/import/validate", new
        {
            rows = new[] { Row("ممنوع", "01000000109", 1000m, "دورة") },
        });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    // ── Import behaviour: money, attribution, atomicity ──

    [Fact]
    public async Task Import_matches_the_cs_name_to_a_user_for_attribution()
    {
        var mgr = await ClientAsAsync("manager");
        (await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[]
            {
                Row("متدرب منسوب", "01000000110", 1000m, await FirstCourseNameAsync(mgr),
                    transfer: await FirstMethodNameAsync(mgr), cs: "خدمة العملاء"),
            },
        })).EnsureSuccessStatusCode();

        var trainees = (await mgr.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
        var t = trainees.Single(x => x.Name == "متدرب منسوب");
        var share = Assert.Single(t.CsShares);
        Assert.Equal("خدمة العملاء", share.UserName); // matched by full name → owns 100%
        Assert.Equal(100m, share.Percent);
    }

    [Fact]
    public async Task Import_keeps_an_unmatched_cs_name_in_the_notes()
    {
        var mgr = await ClientAsAsync("manager");
        (await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[]
            {
                Row("متدرب بلا مطابقة", "01000000111", 1000m, await FirstCourseNameAsync(mgr),
                    transfer: await FirstMethodNameAsync(mgr), cs: "سوزان"),
            },
        })).EnsureSuccessStatusCode();

        var trainees = (await mgr.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
        var t = trainees.Single(x => x.Name == "متدرب بلا مطابقة");
        Assert.Contains("سوزان", t.Notes); // preserved for later correction
    }

    [Fact]
    public async Task Import_rejects_the_whole_batch_when_any_row_is_invalid()
    {
        var mgr = await ClientAsAsync("manager");
        var course = await FirstCourseNameAsync(mgr);
        var method = await FirstMethodNameAsync(mgr);
        var res = await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[]
            {
                Row("صف سليم", "01000000112", 1000m, course, transfer: method),
                Row("", "01000000113", 1000m, course, transfer: method), // missing name
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var trainees = (await mgr.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!;
        Assert.DoesNotContain(trainees, t => t.Name == "صف سليم"); // all-or-nothing
    }

    [Fact]
    public async Task Import_rejects_a_paid_row_with_no_payment_account()
    {
        var mgr = await ClientAsAsync("manager");
        var res = await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("بلا حساب", "01000000114", 4500m, await FirstCourseNameAsync(mgr), transfer: null) },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Import_allows_a_zero_amount_row_without_a_payment_account()
    {
        // no money changed hands, so no account is needed
        var mgr = await ClientAsAsync("manager");
        var res = await mgr.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("بدون دفع", "01000000115", 0m, await FirstCourseNameAsync(mgr), transfer: null) },
        });
        res.EnsureSuccessStatusCode();
        Assert.Equal(1, (await res.Content.ReadFromJsonAsync<ImportTraineesResult>())!.Imported);
    }

    [Fact]
    public async Task Imported_money_is_attributed_to_its_account_in_the_daily_closing()
    {
        var admin = await ClientAsAsync("admin");
        var course = await FirstCourseNameAsync(admin);
        var method = await FirstMethodNameAsync(admin);

        var before = (await admin.GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing"))!;
        var beforeAmount = before.Lines.FirstOrDefault(l => l.Method == method)?.TotalIncoming ?? 0m;

        (await admin.PostAsJsonAsync("/api/trainees/import", new
        {
            rows = new[] { Row("مستورد بحساب", "01000000116", 4500m, course, transfer: method) },
        })).EnsureSuccessStatusCode();

        var after = (await admin.GetFromJsonAsync<DailyClosingDto>("/api/financials/daily-closing"))!;
        var line = after.Lines.Single(l => l.Method == method);
        Assert.Equal(beforeAmount + 4500m, line.TotalIncoming); // money is on a real account
    }

    [Fact]
    public async Task Full_import_validates_and_preserves_partial_payment_fields()
    {
        var admin = await ClientAsAsync("admin");
        var course = await FirstCourseNameAsync(admin);
        var method = await FirstMethodNameAsync(admin);
        var phone = "01000000991";
        var row = new
        {
            name = "Full sheet trainee", phone, phone2 = "01100000991", courseName = course,
            totalPrice = 5000m, paidAmount = 2000m, paidStatus = "Partial", transferName = method,
            currency = "Egp", discountPct = 10, discountReason = "Campaign", wantsCert = false,
            marketerName = "Sheet marketer", notes = "Sheet notes", installmentDueDate = "2026-10-15",
            registrationType = "Recorded", leadSource = "Referrals", traineeSource = "Facebook",
            status = "Active", businessDate = "2026-09-01",
        };

        var validation = await admin.PostAsJsonAsync("/api/trainees/import/validate", new { rows = new[] { row } });
        validation.EnsureSuccessStatusCode();
        Assert.True((await validation.Content.ReadFromJsonAsync<ImportValidationResult>())!.Valid);

        (await admin.PostAsJsonAsync("/api/trainees/import", new { rows = new[] { row } })).EnsureSuccessStatusCode();
        var imported = (await admin.GetFromJsonAsync<List<TraineeDto>>("/api/trainees"))!.Single(t => t.Phone1 == phone);
        Assert.Equal(5000m, imported.TotalPrice);
        Assert.Equal(2000m, imported.PaidAmount);
        Assert.Equal(3000m, imported.Remaining);
        Assert.Equal("Installment", imported.PayType);
        Assert.Equal("Recorded", imported.RegistrationType);
        Assert.Equal("Referrals", imported.LeadSource);
        Assert.Equal("2026-09-01", imported.BusinessDate);
    }

    [Fact]
    public async Task Validation_rejects_payment_status_that_disagrees_with_amounts()
    {
        var admin = await ClientAsAsync("admin");
        var result = await admin.PostAsJsonAsync("/api/trainees/import/validate", new
        {
            rows = new[] { new { name = "Mismatch", phone = "01000000992", courseName = await FirstCourseNameAsync(admin), totalPrice = 5000m, paidAmount = 0m, paidStatus = "Paid" } },
        });
        result.EnsureSuccessStatusCode();
        var check = (await result.Content.ReadFromJsonAsync<ImportValidationResult>())!;
        Assert.False(check.Valid);
        Assert.Contains(check.Issues, i => i.Field == "paidStatus");
    }
}
