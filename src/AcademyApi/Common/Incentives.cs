namespace AcademyApi.Common;

/// <summary>Incentive tiers + salary rules (mirrors the frontend): base 80/booking, % bonus by tier.</summary>
public static class IncentiveRules
{
    public const decimal BookingFee = 80m;

    public static readonly (decimal Target, int Bonus)[] Tiers =
    {
        (20m, 10), (30m, 15), (40m, 20), (50m, 25), (70m, 40), (80m, 60), (100m, 100), (120m, 120), (209.5m, 150),
    };

    /// <summary>Highest bonus % whose target the count has reached (0 if none).</summary>
    public static int AchievedBonus(int count) =>
        Tiers.Where(t => count >= t.Target).Select(t => t.Bonus).DefaultIfEmpty(0).Max();

    /// <summary>Highest tier target the count has reached (null if none).</summary>
    public static decimal? AchievedTarget(int count)
    {
        decimal? hit = null;
        foreach (var t in Tiers)
            if (count >= t.Target) hit = t.Target;
        return hit;
    }

    /// <summary>The next tier above the current count (null if all reached).</summary>
    public static (decimal Target, int Bonus)? NextTier(int count)
    {
        foreach (var t in Tiers)
            if (t.Target > count) return t;
        return null;
    }
}
