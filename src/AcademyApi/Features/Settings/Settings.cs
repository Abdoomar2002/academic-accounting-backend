using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Settings;

public record SettingDto(string Key, string Value);
public record PutSettingRequest(string Value);

/// <summary>
/// Generic key/value settings (e.g. "branding" → JSON) so the browser persists nothing but the token.
/// Reads are open to any signed-in user (branding shows in the header/invoice); writes are admin-only.
/// </summary>
public class GetSettingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/settings/{key}", async (string key, AcademyDbContext db) =>
        {
            var s = await db.Settings.FindAsync(key);
            return Results.Ok(new SettingDto(key, s?.Value ?? ""));
        }).RequireAnyUser().WithTags("Settings");
}

public class PutSettingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/settings/{key}", async (string key, PutSettingRequest req, AcademyDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(key)) return Results.BadRequest(new { error = "المفتاح مطلوب" });
            var s = await db.Settings.FindAsync(key);
            if (s is null)
                db.Settings.Add(new Setting { Key = key, Value = req.Value ?? "" });
            else
            {
                s.Value = req.Value ?? "";
                s.UpdatedAt = DateTimeOffset.UtcNow;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new SettingDto(key, req.Value ?? ""));
        }).RequireAdmin().WithTags("Settings");
}
