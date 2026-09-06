using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Incentives;

/// <summary>Per-user incentive reconciliation — each user's bookings drive their tier, %, and salary.</summary>
public record UserIncentiveDto(
    Guid UserId,
    string Username,
    string FullName,
    string Role,
    decimal BookingCount, // decimal: percentage splits give fractional booking credit (e.g. 0.5)
    decimal TotalCollected,
    /// <summary>The user's own monthly salary (0 when none is set). Adjustable at settlement.</summary>
    decimal FixedSalary,
    decimal BaseSalary,
    decimal? AchievedTarget,
    int BonusPct,
    decimal BonusAmount,
    decimal TotalSalary,
    decimal? NextTarget,
    int? NextBonus,
    decimal RemainingToNext,
    int Rank);

internal static class IncentiveCompute
{
    public static async Task<List<UserIncentiveDto>> LeaderboardAsync(AcademyDbContext db)
    {
        var users = await db.Users.ToListAsync();
        // Who reports to whom — drives the 65/15 split on a team member's bookings.
        var leaderOf = users.Where(u => u.TeamLeaderId is not null)
            .ToDictionary(u => u.Id, u => u.TeamLeaderId!.Value);
        var roleOf = users.ToDictionary(u => u.Id, u => u.Role);

        var map = new Dictionary<Guid, (decimal Count, decimal Collected, decimal Base)>();
        void Add(Guid userId, decimal weight, decimal collected, decimal earned)
        {
            var cur = map.TryGetValue(userId, out var v) ? v : (0m, 0m, 0m);
            map[userId] = (cur.Item1 + weight, cur.Item2 + collected, cur.Item3 + earned);
        }

        /// Credits one registrar's share of a booking, paying their leader the override if any.
        void Credit(Guid userId, decimal weight, decimal paid, LeadSource source)
        {
            var role = roleOf.TryGetValue(userId, out var r) ? r : Role.Cs;
            // The salaried package has its own per-lead rates and no team override — its
            // accounting is deliberately separate from the standard commission scheme.
            if (role == Role.SalariedCs)
            {
                Add(userId, weight, paid * weight, weight * IncentiveRules.FeeFor(role, source));
                return;
            }
            if (leaderOf.TryGetValue(userId, out var leaderId))
            {
                // the same 80 is split: registrar 65, their leader 15
                Add(userId, weight, paid * weight, weight * IncentiveRules.TeamMemberFee);
                // the override is earnings only — it never counts toward the leader's own tier
                Add(leaderId, 0m, 0m, weight * IncentiveRules.TeamLeaderOverride);
            }
            else
            {
                Add(userId, weight, paid * weight, weight * IncentiveRules.BookingFee);
            }
        }

        // Each CS assignee receives their own percentage of the booking (including overlapping
        // credit such as 100/100); the combined assignment is validated at registration/update.
        // withdrawn (refunded) bookings earn no credit, and a booking whose commission has already
        // been PAID OUT (CommissionSettlementId set) drops out so the accrual restarts each run.
        var shared = await db.BookingCsShares
            .Where(s => s.Booking!.Status != TraineeStatus.Withdrawn && s.Booking!.CommissionSettlementId == null)
            .Select(s => new { s.UserId, s.Percent, s.Booking!.PaidAmount, s.Booking!.LeadSource })
            .ToListAsync();
        foreach (var s in shared) Credit(s.UserId, s.Percent / 100m, s.PaidAmount, s.LeadSource);

        // Legacy bookings registered before splits existed still credit their creator in full.
        var legacy = await db.Bookings
            .Where(b => b.Status != TraineeStatus.Withdrawn && b.CommissionSettlementId == null
                        && b.AddedByUserId != null && !b.CsShares.Any())
            .Select(b => new { UserId = b.AddedByUserId!.Value, b.PaidAmount, b.LeadSource })
            .ToListAsync();
        foreach (var b in legacy) Credit(b.UserId, 1m, b.PaidAmount, b.LeadSource);

        var rows = users
            .Select(u =>
            {
                var (count, collected, baseSalary) = map.TryGetValue(u.Id, out var v) ? v : (0m, 0m, 0m);
                return Build(u, count, collected, baseSalary);
            })
            .OrderByDescending(r => r.BookingCount)
            .ThenBy(r => r.FullName)
            .ToList();

        return rows.Select((r, i) => r with { Rank = i + 1 }).ToList();
    }

    /// <param name="baseSalary">
    /// Pre-computed earnings (own bookings at the full fee or the team rate, plus any leader
    /// override). Defaults to count × the standard fee when not supplied.
    /// </param>
    public static UserIncentiveDto Build(AppUser u, decimal count, decimal collected, decimal? baseSalary = null)
    {
        var baseAmount = baseSalary ?? count * IncentiveRules.BookingFee;
        var bonusPct = IncentiveRules.AchievedBonus(count);
        var bonusAmount = Math.Round(baseAmount * bonusPct / 100m);
        // the salary is owed regardless of bookings, so it sits outside the bonus maths
        var fixedSalary = u.MonthlySalary;
        var next = IncentiveRules.NextTier(count);
        return new UserIncentiveDto(
            u.Id, u.Username, u.FullName, u.Role.ToString(),
            count, collected, fixedSalary,
            baseAmount, IncentiveRules.AchievedTarget(count), bonusPct, bonusAmount,
            fixedSalary + baseAmount + bonusAmount,
            next?.Target, next?.Bonus, next is { } n ? Math.Max(0, n.Target - count) : 0, 0);
    }
}

public class LeaderboardEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/incentives/leaderboard", async (AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var rows = await IncentiveCompute.LeaderboardAsync(db);
            var teamUserIds = await TeamLeaderScope.UserIdsAsync(db, me);
            if (teamUserIds is not null)
                rows = rows.Where(r => teamUserIds.Contains(r.UserId)).ToList();

            return Results.Ok(rows.Select((row, index) => row with { Rank = index + 1 }));
        })
            .RequireAnyUser().WithTags("Incentives");
}

public class MyIncentiveEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/incentives/me", async (AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var id = me.Id();
            if (id is null) return Results.Unauthorized();
            var rows = await IncentiveCompute.LeaderboardAsync(db);
            var mine = rows.FirstOrDefault(r => r.UserId == id);
            return mine is null ? Results.NotFound() : Results.Ok(mine);
        }).RequireAnyUser().WithTags("Incentives");
}
