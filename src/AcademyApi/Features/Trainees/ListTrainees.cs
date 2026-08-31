using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

internal static class TraineeQuery
{
    /// <summary>Loads the lookup maps the DTO needs (creator full-name, refund-method name) once per request.</summary>
    public static async Task<(Dictionary<Guid, string> users, Dictionary<Guid, string> methods)> LookupsAsync(AcademyDbContext db)
    {
        var users = await db.Users.ToDictionaryAsync(u => u.Id, u => u.FullName);
        var methods = await db.TransferMethods.ToDictionaryAsync(m => m.Id, m => m.Name);
        return (users, methods);
    }

    public static TraineeDto ToDto(Booking b, Dictionary<Guid, string> users, Dictionary<Guid, string> methods) =>
        b.ToDto(
            b.AddedByUserId is { } uid && users.TryGetValue(uid, out var n) ? n : null,
            b.RefundMethodId is { } rid && methods.TryGetValue(rid, out var m) ? m : null,
            users);
}

public class ListTraineesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/trainees", async (AcademyDbContext db, ClaimsPrincipal me, string? status, string? search, string? commission,
            DateOnly? fromDate, DateOnly? toDate, string? courseName, string? marketerName, string? groupName) =>
        {
            var q = db.Bookings.Include(b => b.Course).Include(b => b.Group).Include(b => b.TransferMethod)
                .Include(b => b.CsShares).AsQueryable();
            // Customer-service staff see the bookings they created OR hold a share in
            // (visibility enforced server-side; managers/admin/ceo see everything).
            if (me.IsInRole(nameof(Role.Cs)) && me.Id() is { } meId)
                q = q.Where(b => b.AddedByUserId == meId || b.CsShares.Any(s => s.UserId == meId));
            // A team leader sees his own registrations plus everything his team registers.
            // Read-only: editing/deleting trainees is manager-level and this role is not.
            else if (me.IsInRole(nameof(Role.TeamLeader)) && me.Id() is { } leaderId)
            {
                var team = await db.Users.Where(u => u.TeamLeaderId == leaderId).Select(u => u.Id).ToListAsync();
                team.Add(leaderId);
                q = q.Where(b => (b.AddedByUserId != null && team.Contains(b.AddedByUserId.Value))
                                 || b.CsShares.Any(s => team.Contains(s.UserId)));
            }

            // Once a booking's commission has been paid out it leaves the working dashboards and
            // stays visible only to admin/CEO for review. They can also filter paid vs unpaid.
            var isReviewer = me.IsInRole(nameof(Role.Admin)) || me.IsInRole(nameof(Role.Ceo));
            if (!isReviewer)
                q = q.Where(b => b.CommissionSettlementId == null);
            else if (string.Equals(commission, "paid", StringComparison.OrdinalIgnoreCase))
                q = q.Where(b => b.CommissionSettlementId != null);
            else if (string.Equals(commission, "unpaid", StringComparison.OrdinalIgnoreCase))
                q = q.Where(b => b.CommissionSettlementId == null);
            // status=all returns every booking; a specific status filters; default = Active only.
            if (!string.IsNullOrWhiteSpace(status) && status.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                // no status filter
            }
            else if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<TraineeStatus>(status, true, out var s))
                q = q.Where(b => b.Status == s);
            else
                q = q.Where(b => b.Status == TraineeStatus.Active);
            if (!string.IsNullOrWhiteSpace(search))
                q = q.Where(b => b.Name.Contains(search) || b.Phone1.Contains(search) || b.Course!.Name.Contains(search));
            // Date range filter
            if (fromDate != null)
                q = q.Where(b => b.BusinessDate >= fromDate);
            if (toDate != null)
                q = q.Where(b => b.BusinessDate <= toDate);
            // Course filter
            if (!string.IsNullOrWhiteSpace(courseName))
                q = q.Where(b => b.Course != null && b.Course.Name == courseName);
            // Marketer filter
            if (!string.IsNullOrWhiteSpace(marketerName))
                q = q.Where(b => b.MarketerName == marketerName);
            // Group filter
            if (!string.IsNullOrWhiteSpace(groupName))
                q = q.Where(b => b.Group != null && b.Group.Name == groupName);
            var list = await q.OrderByDescending(b => b.CreatedAt).ToListAsync();
            var (users, methods) = await TraineeQuery.LookupsAsync(db);
            return Results.Ok(list.Select(b => TraineeQuery.ToDto(b, users, methods)));
        }).RequireAnyUser().WithTags("Trainees");
}

public class GetTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/trainees/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var b = await db.Bookings.Include(x => x.Course).Include(x => x.Group).Include(x => x.TransferMethod)
                .Include(x => x.CsShares)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (b is null) return Results.NotFound();
            var (users, methods) = await TraineeQuery.LookupsAsync(db);
            return Results.Ok(TraineeQuery.ToDto(b, users, methods));
        }).RequireAnyUser().WithTags("Trainees");
}