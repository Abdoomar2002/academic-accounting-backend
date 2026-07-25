using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Catalog;

public record CourseDto(Guid Id, string Name, decimal? PriceEgp, decimal? PriceUsd);
public record UpsertCourseRequest(string Name, decimal? PriceEgp, decimal? PriceUsd);

public class ListCoursesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/courses", async (AcademyDbContext db) =>
                Results.Ok(await db.Courses.OrderBy(c => c.Name)
                    .Select(c => new CourseDto(c.Id, c.Name, c.PriceEgp, c.PriceUsd)).ToListAsync()))
            .RequireAnyUser().WithTags("Catalog");
}

public class CreateCourseEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/courses", async (UpsertCourseRequest req, AcademyDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "اسم الكورس مطلوب" });
            if (await db.Courses.AnyAsync(c => c.Name == req.Name)) return Results.Conflict(new { error = "الكورس موجود بالفعل" });
            var c = new Course { Name = req.Name.Trim(), PriceEgp = req.PriceEgp, PriceUsd = req.PriceUsd };
            db.Courses.Add(c);
            await db.SaveChangesAsync();
            return Results.Created($"/api/courses/{c.Id}", new CourseDto(c.Id, c.Name, c.PriceEgp, c.PriceUsd));
            // Admin-level: courses carry the official prices and are managed only from لوحة الإدارة.
        }).RequireAdmin().WithTags("Catalog");
}

public class UpdateCourseEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/courses/{id:guid}", async (Guid id, UpsertCourseRequest req, AcademyDbContext db) =>
        {
            var c = await db.Courses.FindAsync(id);
            if (c is null) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(req.Name)) c.Name = req.Name.Trim();
            c.PriceEgp = req.PriceEgp;
            c.PriceUsd = req.PriceUsd;
            await db.SaveChangesAsync();
            return Results.Ok(new CourseDto(c.Id, c.Name, c.PriceEgp, c.PriceUsd));
        }).RequireAdmin().WithTags("Catalog");
}

public class DeleteCourseEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/courses/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var c = await db.Courses.FindAsync(id);
            if (c is null) return Results.NotFound();
            if (await db.Bookings.AnyAsync(b => b.CourseId == id))
                return Results.BadRequest(new { error = "لا يمكن حذف كورس مرتبط بحجوزات" });
            db.Courses.Remove(c);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Catalog");
}
