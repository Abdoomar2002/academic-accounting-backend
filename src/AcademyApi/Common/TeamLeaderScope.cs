using System.Security.Claims;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Common;

/// <summary>
/// Central row-level scope for team leaders. A leader can read records owned by them or by one
/// of their direct reports, including bookings shared with any of those users. Other roles keep
/// their existing access rules.
/// </summary>
public static class TeamLeaderScope
{
    /// <summary>Returns null when the current role is not team-scoped.</summary>
    public static async Task<List<Guid>?> UserIdsAsync(AcademyDbContext db, ClaimsPrincipal me)
    {
        if (!me.IsInRole(nameof(Role.TeamLeader))) return null;
        if (me.Id() is not { } leaderId) return [];

        return await db.Users
            .Where(u => u.Id == leaderId || u.TeamLeaderId == leaderId)
            .Select(u => u.Id)
            .ToListAsync();
    }

    /// <summary>
    /// Booking visibility for non-management customer service roles. Regular and salaried CS
    /// users see only bookings they own or share; team leaders see their own team scope.
    /// Null means the current role is unrestricted.
    /// </summary>
    public static async Task<List<Guid>?> BookingUserIdsAsync(AcademyDbContext db, ClaimsPrincipal me)
    {
        if (me.IsInRole(nameof(Role.Cs)) || me.IsInRole(nameof(Role.SalariedCs)))
            return me.Id() is { } userId ? [userId] : [];

        return await UserIdsAsync(db, me);
    }

    public static IQueryable<Booking> RestrictBookings(IQueryable<Booking> query, List<Guid>? userIds) =>
        userIds is null
            ? query
            : query.Where(b =>
                (b.AddedByUserId != null && userIds.Contains(b.AddedByUserId.Value)) ||
                b.CsShares.Any(s => userIds.Contains(s.UserId)));
}
