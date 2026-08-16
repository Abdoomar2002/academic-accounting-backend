using AcademyApi.Domain;

namespace AcademyApi.Common;

/// <summary>Incentive tiers + salary rules (mirrors the frontend): base 80/booking, % bonus by tier.</summary>
public static class IncentiveRules
{
    public const decimal BookingFee = 80m;

    /// <summary>
    /// When the registering customer-service user belongs to a team, the same 80 per booking is
    /// split: the registrar keeps 65 and their team leader earns a 15 override. A team leader's
    /// OWN registrations still pay the full <see cref="BookingFee"/>.
    /// </summary>
    public const decimal TeamMemberFee = 65m;
    public const decimal TeamLeaderOverride = 15m;

    // ── Salaried customer-service package (Role.SalariedCs) ──
    /// <summary>Paid every pay period regardless of how many bookings were made.</summary>
    public const decimal SalariedCsFixedSalary = 3000m;
    /// <summary>Leads that came through the academy's own page earn this instead of the full fee.</summary>
    public const decimal SalariedCsPageFee = 30m;

    /// <summary>
    /// Per-booking fee for a registrar. The salaried package pays the standard fee for walk-in
    /// and ads leads but a reduced one for page leads; every other role is unaffected.
    /// </summary>
    public static decimal FeeFor(Role role, LeadSource source) =>
        role == Role.SalariedCs && source == LeadSource.Page ? SalariedCsPageFee : BookingFee;

    /// <summary>Fixed per-period salary that is owed no matter how the month went.</summary>
    public static decimal FixedSalaryFor(Role role) =>
        role == Role.SalariedCs ? SalariedCsFixedSalary : 0m;

    public static readonly (decimal Target, int Bonus)[] Tiers =
    {
        (20m, 10), (30m, 15), (40m, 20), (50m, 25), (70m, 40), (80m, 60), (100m, 100), (120m, 120), (209.5m, 150),
    };

    // Counts are decimal: with percentage splits a user can own e.g. 0.5 of a booking.

    /// <summary>Highest bonus % whose target the count has reached (0 if none).</summary>
    public static int AchievedBonus(decimal count) =>
        Tiers.Where(t => count >= t.Target).Select(t => t.Bonus).DefaultIfEmpty(0).Max();

    /// <summary>Highest tier target the count has reached (null if none).</summary>
    public static decimal? AchievedTarget(decimal count)
    {
        decimal? hit = null;
        foreach (var t in Tiers)
            if (count >= t.Target) hit = t.Target;
        return hit;
    }

    /// <summary>The next tier above the current count (null if all reached).</summary>
    public static (decimal Target, int Bonus)? NextTier(decimal count)
    {
        foreach (var t in Tiers)
            if (t.Target > count) return t;
        return null;
    }
}
