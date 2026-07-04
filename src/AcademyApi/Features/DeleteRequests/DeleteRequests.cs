using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.DeleteRequests;

public record CreateDeleteRequest(Guid TargetId, string Reason);
public record DeleteRequestDto(Guid Id, Guid TargetId, string TraineeName, string? CourseName, string Reason,
    string Status, string? RequestedByName, string CreatedAt, string? DecidedByName, string? DecidedAt);

/// <summary>A non-admin asks to delete a booking; an admin approves (which deletes it) or rejects.</summary>
public class CreateDeleteRequestEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/delete-requests", async (CreateDeleteRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            if (string.IsNullOrWhiteSpace(req.Reason)) return Results.BadRequest(new { error = "سبب طلب الحذف مطلوب" });
            var b = await db.Bookings.Include(x => x.Course).FirstOrDefaultAsync(x => x.Id == req.TargetId);
            if (b is null) return Results.NotFound(new { error = "الحجز غير موجود" });

            var dr = new DeleteRequest
            {
                EntityKind = "booking",
                TargetId = req.TargetId,
                TraineeName = b.Name,
                CourseName = b.Course?.Name,
                Reason = req.Reason.Trim(),
                RequestedByUserId = me.Id(),
                Status = "pending",
            };
            db.DeleteRequests.Add(dr);
            await db.SaveChangesAsync();
            return Results.Created($"/api/delete-requests/{dr.Id}", new { dr.Id });
        }).RequireAnyUser().WithTags("DeleteRequests");
}

public class ListDeleteRequestsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/delete-requests", async (AcademyDbContext db, string? status) =>
        {
            var users = await db.Users.ToDictionaryAsync(u => u.Id, u => u.FullName);
            var q = db.DeleteRequests.AsQueryable();
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            var list = await q.OrderByDescending(d => d.CreatedAt).ToListAsync();
            return Results.Ok(list.Select(d => new DeleteRequestDto(
                d.Id, d.TargetId, d.TraineeName, d.CourseName, d.Reason, d.Status,
                d.RequestedByUserId is { } rid && users.TryGetValue(rid, out var rn) ? rn : null,
                d.CreatedAt.ToString("yyyy-MM-dd'T'HH:mm:ss"),
                d.DecidedByUserId is { } did && users.TryGetValue(did, out var dn) ? dn : null,
                d.DecidedAt?.ToString("yyyy-MM-dd'T'HH:mm:ss"))));
        }).RequireAdmin().WithTags("DeleteRequests");
}

public class ApproveDeleteRequestEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/delete-requests/{id:guid}/approve", async (Guid id, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var dr = await db.DeleteRequests.FindAsync(id);
            if (dr is null) return Results.NotFound();
            if (dr.Status != "pending") return Results.BadRequest(new { error = "تم البت في الطلب بالفعل" });

            var b = await db.Bookings.FindAsync(dr.TargetId);
            if (b is not null)
            {
                var linked = await db.InstallmentPayments.Where(p => p.BookingId == b.Id).ToListAsync();
                foreach (var p in linked) p.BookingId = null;
                // a withdrawn booking's refund expense must go with it, or the outflow stays on the books
                await Trainees.RefundBookkeeping.RemoveRefundExpenseAsync(db, b);
                db.Bookings.Remove(b);
            }
            dr.Status = "approved";
            dr.DecidedByUserId = me.Id();
            dr.DecidedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { dr.Id, dr.Status });
        }).RequireAdmin().WithTags("DeleteRequests");
}

public class RejectDeleteRequestEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/delete-requests/{id:guid}/reject", async (Guid id, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var dr = await db.DeleteRequests.FindAsync(id);
            if (dr is null) return Results.NotFound();
            if (dr.Status != "pending") return Results.BadRequest(new { error = "تم البت في الطلب بالفعل" });
            dr.Status = "rejected";
            dr.DecidedByUserId = me.Id();
            dr.DecidedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { dr.Id, dr.Status });
        }).RequireAdmin().WithTags("DeleteRequests");
}
