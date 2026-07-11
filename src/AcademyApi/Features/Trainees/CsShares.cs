using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

/// <summary>A requested split entry: user + their percentage of the booking.</summary>
public record CsShareInput(Guid UserId, decimal Percent);

/// <summary>A stored split entry, with the user's name for display.</summary>
public record CsShareDto(Guid UserId, string UserName, decimal Percent);

/// <summary>
/// Booking↔customer-service is one-to-many with percentages: a booking can be split between
/// several CS users (50/50, 70/30, …) and the percentages must always total exactly 100.
/// When the client sends no split, the registering user gets 100% (the old behavior).
/// </summary>
public static class CsShareLogic
{
    public static async Task<(List<BookingCsShare>? Shares, string? Error)> BuildAsync(
        AcademyDbContext db, List<CsShareInput>? inputs, Guid? fallbackUserId)
    {
        if (inputs is null || inputs.Count == 0)
            return (fallbackUserId is { } uid
                ? new List<BookingCsShare> { new() { UserId = uid, Percent = 100m } }
                : new List<BookingCsShare>(), null);

        if (inputs.Any(s => s.Percent <= 0 || s.Percent > 100))
            return (null, "نسبة كل مسؤول يجب أن تكون أكبر من صفر وحتى 100");
        if (inputs.Select(s => s.UserId).Distinct().Count() != inputs.Count)
            return (null, "لا يمكن تكرار نفس المستخدم في توزيع النسب");
        if (inputs.Sum(s => s.Percent) != 100m)
            return (null, "مجموع نسب خدمة العملاء يجب أن يساوي 100%");

        var ids = inputs.Select(s => s.UserId).ToList();
        var found = await db.Users.CountAsync(u => ids.Contains(u.Id));
        if (found != ids.Count) return (null, "أحد المستخدمين في التوزيع غير موجود");

        return (inputs.Select(s => new BookingCsShare { UserId = s.UserId, Percent = s.Percent }).ToList(), null);
    }

    /// <summary>
    /// Display string kept in Booking.CsName so every legacy consumer (tables, CSV, invoice)
    /// keeps working: single owner → plain name; split → "منى 50% + أحمد 50%".
    /// </summary>
    public static string DisplayName(ICollection<BookingCsShare> shares, IReadOnlyDictionary<Guid, string> userNames)
    {
        if (shares.Count == 0) return "";
        if (shares.Count == 1) return userNames.TryGetValue(shares.First().UserId, out var n) ? n : "";
        return string.Join(" + ", shares
            .OrderByDescending(s => s.Percent)
            .Select(s => $"{(userNames.TryGetValue(s.UserId, out var n) ? n : "؟")} {s.Percent:0.#}%"));
    }

    public static List<CsShareDto> ToDtos(ICollection<BookingCsShare> shares, IReadOnlyDictionary<Guid, string> userNames) =>
        shares.OrderByDescending(s => s.Percent)
            .Select(s => new CsShareDto(s.UserId, userNames.TryGetValue(s.UserId, out var n) ? n : "", s.Percent))
            .ToList();
}
