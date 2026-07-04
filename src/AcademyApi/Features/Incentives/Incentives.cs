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
    int BookingCount,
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
        // bind each booking to the user who created it; withdrawn (refunded) bookings earn no credit
        var byUser = await db.Bookings
            .Where(b => b.Status != TraineeStatus.Withdrawn && b.AddedByUserId != null)
            .GroupBy(b => b.AddedByUserId!.Value)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Collected = g.Sum(b => b.PaidAmount) })
            .ToListAsync();
        var map = byUser.ToDictionary(x => x.UserId, x => (x.Count, x.Collected));

        var rows = users
            .Select(u =>
            {
                var (count, collected) = map.TryGetValue(u.Id, out var v) ? v : (0, 0m);
                return Build(u, count, collected);
            })
            .OrderByDescending(r => r.BookingCount)
            .ThenBy(r => r.FullName)
            .ToList();

        return rows.Select((r, i) => r with { Rank = i + 1 }).ToList();
    }

    public static UserIncentiveDto Build(AppUser u, int count, decimal collected)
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
