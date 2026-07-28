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
        var map = new Dictionary<Guid, (decimal Count, decimal Collected)>();
        void Credit(Guid userId, decimal weight, decimal paid)
        {
            var cur = map.TryGetValue(userId, out var v) ? v : (0m, 0m);
            map[userId] = (cur.Item1 + weight, cur.Item2 + paid * weight);
        }

        // A booking's credit is split between its CS shares by percentage (50/50, 70/30, …);
        // withdrawn (refunded) bookings earn no credit, and a booking whose commission has already
        // been PAID OUT (CommissionSettlementId set) drops out so the accrual restarts each run.
        var shared = await db.BookingCsShares
            .Where(s => s.Booking!.Status != TraineeStatus.Withdrawn && s.Booking!.CommissionSettlementId == null)
            .Select(s => new { s.UserId, s.Percent, s.Booking!.PaidAmount })
            .ToListAsync();
        foreach (var s in shared) Credit(s.UserId, s.Percent / 100m, s.PaidAmount);

        // Legacy bookings registered before splits existed still credit their creator in full.
        var legacy = await db.Bookings
            .Where(b => b.Status != TraineeStatus.Withdrawn && b.CommissionSettlementId == null
                        && b.AddedByUserId != null && !b.CsShares.Any())
            .Select(b => new { UserId = b.AddedByUserId!.Value, b.PaidAmount })
            .ToListAsync();
        foreach (var b in legacy) Credit(b.UserId, 1m, b.PaidAmount);

        var rows = users
            .Select(u =>
            {
                var (count, collected) = map.TryGetValue(u.Id, out var v) ? v : (0m, 0m);
                return Build(u, count, collected);
            })
            .OrderByDescending(r => r.BookingCount)
            .ThenBy(r => r.FullName)
            .ToList();

        return rows.Select((r, i) => r with { Rank = i + 1 }).ToList();
    }

    public static UserIncentiveDto Build(AppUser u, decimal count, decimal collected)
    {
        var baseSalary = count * IncentiveRules.BookingFee;
        var bonusPct = IncentiveRules.AchievedBonus(count);
        var bonusAmount = Math.Round(baseSalary * bonusPct / 100m);
        var next = IncentiveRules.NextTier(count);
        return new UserIncentiveDto(
            u.Id, u.Username, u.FullName, u.Role.ToString(),
            count, collected,
            baseSalary, IncentiveRules.AchievedTarget(count), bonusPct, bonusAmount, baseSalary + bonusAmount,
            next?.Target, next?.Bonus, next is { } n ? Math.Max(0, n.Target - count) : 0, 0);
    }
}

public class LeaderboardEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/incentives/leaderboard", async (AcademyDbContext db) =>
                Results.Ok(await IncentiveCompute.LeaderboardAsync(db)))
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
