using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

/// <summary>One Excel row: name, phone, amount paid, payment method, CS name, course, group.</summary>
public record ImportTraineeRow(
    string Name, string Phone, decimal Amount,
    string? TransferName, string? CsName, string CourseName, string? GroupName);

public record ImportTraineesRequest(List<ImportTraineeRow> Rows);

/// <summary>A blocking problem (Issue) or an advisory note (Warning) on a 1-based row.</summary>
public record ImportRowIssue(int Row, string Field, string Message);

/// <summary>
/// Dry-run outcome: what is wrong, and what the import would create given the CALLER's permissions.
/// </summary>
public record ImportValidationResult(
    bool Valid,
    int RowCount,
    List<ImportRowIssue> Issues,
    List<ImportRowIssue> Warnings,
    List<string> CoursesToCreate,
    List<string> GroupsToCreate);

public record ImportTraineesResult(int Imported, int CreatedCourses, int CreatedGroups, int CreatedMethods);

/// <summary>
/// Batch import from an Excel sheet (upload → edit → validate → confirm).
///
/// AUTHORIZATION: the import is never a backdoor around the catalog permissions. It may only
/// create a course/group when the caller could create it through the normal endpoint, and it
/// NEVER creates payment methods — accounts are an admin concern managed from لوحة الإدارة, and a
/// spreadsheet is the worst possible place to mint one. Anything missing is reported as a blocking
/// issue telling the user to have it added properly first.
/// </summary>
public static class ImportLogic
{
    /// <summary>Courses are admin-managed; groups are manager-managed (they own the /groups screen).</summary>
    public static bool CanCreateCourses(ClaimsPrincipal me) =>
        me.IsInRole(nameof(Role.Admin)) || me.IsInRole(nameof(Role.Ceo));

    public static bool CanCreateGroups(ClaimsPrincipal me) =>
        CanCreateCourses(me) || me.IsInRole(nameof(Role.Manager));

    public static async Task<ImportValidationResult> ValidateAsync(
        AcademyDbContext db, ClaimsPrincipal me, List<ImportTraineeRow> rows)
    {
        var issues = new List<ImportRowIssue>();
        var warnings = new List<ImportRowIssue>();
        var coursesToCreate = new List<string>();
        var groupsToCreate = new List<string>();

        var courses = await db.Courses.Select(c => c.Name).ToListAsync();
        var groups = await db.Groups.Include(g => g.Course)
            .Select(g => new { g.Name, CourseName = g.Course!.Name }).ToListAsync();
        var methods = await db.TransferMethods.Select(t => t.Name).ToListAsync();
        var userNames = await db.Users.Select(u => u.FullName).ToListAsync();
        var existing = await db.Bookings.Include(b => b.Course)
            .Select(b => new { b.Phone1, CourseName = b.Course!.Name }).ToListAsync();

        var canCreateCourses = CanCreateCourses(me);
        var canCreateGroups = CanCreateGroups(me);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < rows.Count; i++)
        {
            var n = i + 1;
            var r = rows[i];
            var name = (r.Name ?? "").Trim();
            var phone = (r.Phone ?? "").Trim();
            var course = (r.CourseName ?? "").Trim();
            var group = (r.GroupName ?? "").Trim();
            var method = (r.TransferName ?? "").Trim();
            var cs = (r.CsName ?? "").Trim();

            if (name.Length == 0) issues.Add(new(n, "name", "الاسم مطلوب"));
            if (phone.Length == 0) issues.Add(new(n, "phone", "رقم الموبايل مطلوب"));
            if (r.Amount < 0) issues.Add(new(n, "amount", "المبلغ لا يمكن أن يكون بالسالب"));

            // money must land on a real, already-approved account
            if (r.Amount > 0 && method.Length == 0)
                issues.Add(new(n, "transferName", "طريقة الدفع مطلوبة لأن هناك مبلغاً مدفوعاً"));
            else if (method.Length > 0 && !methods.Contains(method, StringComparer.OrdinalIgnoreCase))
                issues.Add(new(n, "transferName",
                    $"طريقة الدفع \"{method}\" غير موجودة — يجب أن يضيفها المدير من لوحة الإدارة أولاً"));

            if (course.Length == 0)
            {
                issues.Add(new(n, "courseName", "اسم الكورس مطلوب"));
            }
            else if (!courses.Contains(course, StringComparer.OrdinalIgnoreCase))
            {
                if (!canCreateCourses)
                    issues.Add(new(n, "courseName",
                        $"الكورس \"{course}\" غير موجود — يجب أن يضيفه المدير من لوحة الإدارة أولاً"));
                else if (!coursesToCreate.Contains(course, StringComparer.OrdinalIgnoreCase))
                    coursesToCreate.Add(course);
            }

            if (group.Length > 0 && course.Length > 0 &&
                !groups.Any(g => g.Name.Equals(group, StringComparison.OrdinalIgnoreCase)
                                 && g.CourseName.Equals(course, StringComparison.OrdinalIgnoreCase)))
            {
                var label = $"{group} ({course})";
                if (!canCreateGroups)
                    issues.Add(new(n, "groupName", $"الجروب \"{group}\" غير موجود لهذا الكورس — اطلب إضافته أولاً"));
                else if (!groupsToCreate.Contains(label))
                    groupsToCreate.Add(label);
            }

            // advisory: the sheet's CS name isn't a system user → the importer will own the record
            if (cs.Length > 0 && !userNames.Contains(cs, StringComparer.OrdinalIgnoreCase))
                warnings.Add(new(n, "csName",
                    $"\"{cs}\" ليس مستخدماً في النظام — سيُنسب السجل لك ويُحفظ الاسم في الملاحظات"));

            // advisory: likely a re-import of the same person into the same course
            if (phone.Length > 0 && course.Length > 0 &&
                existing.Any(b => b.Phone1 == phone && b.CourseName.Equals(course, StringComparison.OrdinalIgnoreCase)))
                warnings.Add(new(n, "phone", "هذا الرقم مسجل بالفعل في نفس الكورس — تأكد أنه ليس تكراراً"));

            // duplicate rows inside the same sheet
            var key = phone + "|" + course;
            if (phone.Length > 0 && course.Length > 0 && !seen.Add(key))
                warnings.Add(new(n, "phone", "صف مكرر داخل نفس الملف (نفس الرقم ونفس الكورس)"));
        }

        return new ImportValidationResult(issues.Count == 0, rows.Count, issues, warnings,
            coursesToCreate, groupsToCreate);
    }
}

/// <summary>Dry run: reports issues/warnings and what would be created. Writes nothing.</summary>
public class ValidateImportEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/trainees/import/validate", async (ImportTraineesRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            if (req.Rows is not { Count: > 0 }) return Results.BadRequest(new { error = "لا توجد صفوف للتحقق" });
            if (req.Rows.Count > 500) return Results.BadRequest(new { error = "الحد الأقصى 500 صف في الاستيراد الواحد" });
            return Results.Ok(await ImportLogic.ValidateAsync(db, me, req.Rows));
        }).RequireManager().WithTags("Trainees");
}

public class ImportTraineesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/trainees/import", async (ImportTraineesRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            if (req.Rows is not { Count: > 0 }) return Results.BadRequest(new { error = "لا توجد صفوف للاستيراد" });
            if (req.Rows.Count > 500) return Results.BadRequest(new { error = "الحد الأقصى 500 صف في الاستيراد الواحد" });

            // the same validation the dry run reports — the client can never skip it
            var check = await ImportLogic.ValidateAsync(db, me, req.Rows);
            if (!check.Valid)
                return Results.BadRequest(new
                {
                    error = string.Join(" | ", check.Issues.Select(i => $"صف {i.Row}: {i.Message}")),
                    issues = check.Issues,
                });

            var meId = me.Id();
            var users = await db.Users.ToListAsync();
            var userNames = users.ToDictionary(u => u.Id, u => u.FullName);
            var courses = await db.Courses.ToListAsync();
            var groups = await db.Groups.Include(g => g.Course).ToListAsync();
            var methods = await db.TransferMethods.ToListAsync();
            int newCourses = 0, newGroups = 0;

            foreach (var r in req.Rows)
            {
                var courseName = r.CourseName.Trim();
                var course = courses.FirstOrDefault(c => c.Name.Equals(courseName, StringComparison.OrdinalIgnoreCase));
                if (course is null)
                {
                    course = new Course { Name = courseName };
                    db.Courses.Add(course);
                    courses.Add(course);
                    newCourses++;
                }

                Group? group = null;
                var groupName = r.GroupName?.Trim();
                if (!string.IsNullOrEmpty(groupName))
                {
                    group = groups.FirstOrDefault(g => g.Name.Equals(groupName, StringComparison.OrdinalIgnoreCase)
                                                       && (g.Course?.Name ?? "").Equals(courseName, StringComparison.OrdinalIgnoreCase));
                    if (group is null)
                    {
                        group = new Group { Course = course, Name = groupName };
                        db.Groups.Add(group);
                        groups.Add(group);
                        newGroups++;
                    }
                }

                // methods are never created here — validation guarantees this resolves
                var methodName = r.TransferName?.Trim();
                var method = string.IsNullOrEmpty(methodName)
                    ? null
                    : methods.FirstOrDefault(m => m.Name.Equals(methodName, StringComparison.OrdinalIgnoreCase));

                var csName = r.CsName?.Trim();
                var csUser = string.IsNullOrEmpty(csName)
                    ? null
                    : users.FirstOrDefault(u => u.FullName.Trim().Equals(csName, StringComparison.OrdinalIgnoreCase));
                var ownerId = csUser?.Id ?? meId;
                var notes = "مستورد من ملف Excel";
                if (csUser is null && !string.IsNullOrEmpty(csName)) notes += $" — خدمة العملاء بالملف: {csName}";

                var booking = new Booking
                {
                    Name = r.Name.Trim(),
                    Phone1 = r.Phone.Trim(),
                    Course = course,
                    Group = group,
                    TransferMethod = method,
                    Currency = Currency.Egp,
                    PayType = PayType.Full,
                    TotalPrice = r.Amount,
                    OriginalPrice = r.Amount,
                    PaidAmount = r.Amount,
                    Remaining = 0,
                    Status = TraineeStatus.Active,
                    RegistrationType = RegistrationType.OldGroup, // sheet imports are historical enrollments
                    MarketerName = "استيراد Excel",
                    Notes = notes,
                    BusinessDate = DateOnly.FromDateTime(DateTime.Today),
                    AddedByUserId = meId,
                };
                if (ownerId is { } oid)
                {
                    booking.CsShares.Add(new BookingCsShare { UserId = oid, Percent = 100m });
                    booking.CsName = userNames.TryGetValue(oid, out var n) ? n : csName ?? "";
                }
                db.Bookings.Add(booking);
            }

            await db.SaveChangesAsync(); // one transaction — the whole sheet lands or nothing does
            return Results.Ok(new ImportTraineesResult(req.Rows.Count, newCourses, newGroups, 0));
        }).RequireManager().WithTags("Trainees");
}
