using AcademyApi.Common;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Marketing;

public record VerifyLeadsRequest(List<string> Phones);
public record LeadResultDto(string Phone, bool Matched, string? TraineeName, string? Course, string? Status);
public record VerifyLeadsResponse(int Total, int Matched, int Missed, double ConversionRate, List<LeadResultDto> Results);

/// <summary>
/// Marketing &amp; Lead Verification: cross-references a list of lead phone numbers against registered
/// trainees and reports verified conversions vs. misses (ROI proof).
/// </summary>
public class VerifyLeadsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/marketing/verify-leads", Handle).RequireMarketing().WithTags("Marketing");

    private static string Digits(string? s) => new(string.Concat((s ?? "").Where(char.IsDigit)).TakeLast(10).ToArray());

    private static async Task<IResult> Handle(VerifyLeadsRequest req, AcademyDbContext db)
    {
        var phones = (req.Phones ?? [])
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Distinct()
            .ToList();
        if (phones.Count == 0) return Results.BadRequest(new { error = "أدخل أرقام هواتف للتحقق" });

        var bookings = await db.Bookings.Include(b => b.Course)
            .Select(b => new { b.Name, b.Phone1, b.Phone2, Course = b.Course!.Name, b.Status })
            .ToListAsync();

        // index registered trainees by normalized phone (last 10 digits)
        var index = new Dictionary<string, (string Name, string Course, string Status)>();
        foreach (var b in bookings)
        {
            foreach (var raw in new[] { b.Phone1, b.Phone2 })
            {
                var key = Digits(raw);
                if (key.Length >= 7 && !index.ContainsKey(key))
                    index[key] = (b.Name, b.Course, b.Status.ToString());
            }
        }

        var results = phones.Select(p =>
        {
            var key = Digits(p);
            if (index.TryGetValue(key, out var hit))
                return new LeadResultDto(p, true, hit.Name, hit.Course, hit.Status);
            return new LeadResultDto(p, false, null, null, null);
        }).ToList();

        var matched = results.Count(r => r.Matched);
        var rate = Math.Round(matched * 100.0 / results.Count, 1);
        return Results.Ok(new VerifyLeadsResponse(results.Count, matched, results.Count - matched, rate, results));
    }
}
