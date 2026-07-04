using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Catalog;

public record GroupInstallmentDto(string DueDateLabel, decimal Amount);
public record GroupDto(Guid Id, Guid CourseId, string CourseName, string Name, string? Schedule, string? ManagerName,
    string? ManagerPhone, string? Lecturer, bool IncludesCert, List<GroupInstallmentDto> Installments);
public record CreateGroupRequest(Guid CourseId, string Name, string? Schedule, string? ManagerName, string? ManagerPhone,
    string? Lecturer, bool IncludesCert, List<GroupInstallmentDto>? Installments);

public class ListGroupsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/groups", async (AcademyDbContext db) =>
                Results.Ok(await db.Groups.Include(g => g.Course).Include(g => g.Installments)
                    .Select(g => new GroupDto(g.Id, g.CourseId, g.Course!.Name, g.Name, g.Schedule, g.ManagerName,
                        g.ManagerPhone, g.Lecturer, g.IncludesCert,
                        g.Installments.Select(i => new GroupInstallmentDto(i.DueDateLabel, i.Amount)).ToList()))
                    .ToListAsync()))
            .RequireAnyUser().WithTags("Catalog");
}

public class CreateGroupEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/groups", async (CreateGroupRequest req, AcademyDbContext db) =>
        {
            if (!await db.Courses.AnyAsync(c => c.Id == req.CourseId)) return Results.BadRequest(new { error = "الكورس غير موجود" });
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "اسم الجروب مطلوب" });
            var g = new Group
            {
                CourseId = req.CourseId,
                Name = req.Name.Trim(),
                Schedule = req.Schedule,
                ManagerName = req.ManagerName,
                ManagerPhone = req.ManagerPhone,
                Lecturer = req.Lecturer,
                IncludesCert = req.IncludesCert,
                Installments = (req.Installments ?? [])
                    .Select(i => new GroupInstallment { DueDateLabel = i.DueDateLabel, Amount = i.Amount }).ToList(),
            };
            db.Groups.Add(g);
            await db.SaveChangesAsync();
            return Results.Created($"/api/groups/{g.Id}", new { g.Id });
        }).RequireManager().WithTags("Catalog");
}

public class UpdateGroupEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/groups/{id:guid}", async (Guid id, CreateGroupRequest req, AcademyDbContext db) =>
        {
            var g = await db.Groups.Include(x => x.Installments).FirstOrDefaultAsync(x => x.Id == id);
            if (g is null) return Results.NotFound();
            if (req.CourseId != Guid.Empty)
            {
                if (!await db.Courses.AnyAsync(c => c.Id == req.CourseId)) return Results.BadRequest(new { error = "الكورس غير موجود" });
                g.CourseId = req.CourseId;
            }
            if (!string.IsNullOrWhiteSpace(req.Name)) g.Name = req.Name.Trim();
            g.Schedule = req.Schedule;
            g.ManagerName = req.ManagerName;
            g.ManagerPhone = req.ManagerPhone;
            g.Lecturer = req.Lecturer;
            g.IncludesCert = req.IncludesCert;
            // replace the installment plan wholesale (remove old, insert new — don't reassign the
            // tracked navigation collection, which would confuse EF's change tracker)
            if (req.Installments is not null)
            {
                db.GroupInstallments.RemoveRange(g.Installments.ToList());
                foreach (var i in req.Installments)
                    db.GroupInstallments.Add(new GroupInstallment { GroupId = g.Id, DueDateLabel = i.DueDateLabel, Amount = i.Amount });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { g.Id });
        }).RequireManager().WithTags("Catalog");
}

public class DeleteGroupEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/groups/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var g = await db.Groups.FindAsync(id);
            if (g is null) return Results.NotFound();
            db.Groups.Remove(g);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireManager().WithTags("Catalog");
}
