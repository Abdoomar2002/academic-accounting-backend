using System.Diagnostics;
using System.Security.Claims;
using System.Text.RegularExpressions;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Infrastructure.Logging;

/// <summary>
/// Request logging + audit trail for every /api call:
///  • POST/PUT/DELETE are written to daily per-section files (logs/{section}/yyyy-MM-dd.log)
///    AND inserted as an AuditLogs row (who, role, action, payload, status, duration).
///  • Every failure — unhandled exception or 4xx/5xx — additionally lands in logs/errors/
///    with the full exception, so future bugs can be traced to their cause.
/// Login requests are excluded from body capture and auditing (credentials are never persisted);
/// password fields in other payloads (e.g. user creation) are redacted.
/// </summary>
public class RequestAuditMiddleware(RequestDelegate next, SectionFileLogger files, IServiceScopeFactory scopes)
{
    private const int MaxPayloadChars = 4000;
    private static readonly Regex PasswordField = new("(\"[^\"]*password[^\"]*\"\\s*:\\s*\")[^\"]*(\")",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api", out var rest))
        {
            await next(context);
            return;
        }

        var method = context.Request.Method;
        var isMutation = HttpMethods.IsPost(method) || HttpMethods.IsPut(method)
                         || HttpMethods.IsDelete(method) || HttpMethods.IsPatch(method);
        var segments = rest.Value?.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var section = segments.Length > 0 ? segments[0] : "misc";
        var isAuth = section == "auth";

        // capture the mutating request's body (never for /api/auth — credentials stay out of logs)
        var payload = "";
        if (isMutation && !isAuth && context.Request.ContentLength is > 0)
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            payload = await reader.ReadToEndAsync();
            context.Request.Body.Position = 0;
            payload = PasswordField.Replace(payload, "$1***$2");
            if (payload.Length > MaxPayloadChars) payload = payload[..MaxPayloadChars] + "…";
        }
        var entityBefore = HttpMethods.IsDelete(method)
            ? await CaptureDeletedEntityAsync(section, segments)
            : null;

        var sw = Stopwatch.StartNew();
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var line = Line(context, section, 500, sw.ElapsedMilliseconds) +
                       (payload.Length > 0 ? $"\n  payload: {payload}" : "") +
                       $"\n  EXCEPTION: {ex}";
            files.Write(section, line);
            files.Write("errors", line);
            if (isMutation && !isAuth)
            {
                await SaveAuditAsync(context, section, segments, 500, sw.ElapsedMilliseconds, payload,
                    $"{ex.GetType().Name}: {ex.Message}");
                await WriteStructuredAsync(context, section, segments, 500, sw.ElapsedMilliseconds, payload,
                    $"{ex.GetType().Name}: {ex.Message}", entityBefore);
            }
            throw;
        }
        sw.Stop();

        var status = context.Response.StatusCode;
        if (isMutation)
            files.Write(section, Line(context, section, status, sw.ElapsedMilliseconds) +
                                 (payload.Length > 0 ? $"\n  payload: {payload}" : ""));
        // failures of ANY verb (including reads) are collected centrally for diagnosis
        if (status >= 400)
            files.Write("errors", Line(context, section, status, sw.ElapsedMilliseconds) +
                                  (payload.Length > 0 ? $"\n  payload: {payload}" : ""));

        if (isMutation && !isAuth)
        {
            await SaveAuditAsync(context, section, segments, status, sw.ElapsedMilliseconds, payload, null);
            await WriteStructuredAsync(context, section, segments, status, sw.ElapsedMilliseconds, payload, null, entityBefore);
        }
    }

    private async Task WriteStructuredAsync(HttpContext context, string section, string[] segments,
        int status, long ms, string payload, string? error, object? entityBefore)
    {
        try
        {
            object? state = null;
            string database = "unavailable", dataSource = "unavailable";
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            var connection = db.Database.GetDbConnection();
            database = connection.Database;
            dataSource = connection.DataSource;
            if (status < 300)
            {
                // A compact after-state makes mass deletion/reset incidents immediately visible.
                state = new
                {
                    bookings = await db.Bookings.CountAsync(),
                    activeBookings = await db.Bookings.CountAsync(b => b.Status == TraineeStatus.Active),
                    postponedBookings = await db.Bookings.CountAsync(b => b.Status == TraineeStatus.Postponed),
                    withdrawnBookings = await db.Bookings.CountAsync(b => b.Status == TraineeStatus.Withdrawn),
                    installments = await db.InstallmentPayments.CountAsync(),
                    incomes = await db.Incomes.CountAsync(),
                    expenses = await db.Expenses.CountAsync(),
                };
            }
            files.WriteJson("audit", new
            {
                timestampUtc = DateTimeOffset.UtcNow,
                traceId = context.TraceIdentifier,
                method = context.Request.Method,
                path = context.Request.Path.Value,
                section,
                action = ActionOf(context, segments),
                entityId = segments.FirstOrDefault(s => Guid.TryParse(s, out _)),
                statusCode = status,
                durationMs = ms,
                actor = new
                {
                    id = context.User.Id(), username = context.User.Identity?.Name,
                    fullName = context.User.FullName(), role = context.User.FindFirstValue(ClaimTypes.Role),
                    ip = context.Connection.RemoteIpAddress?.ToString(),
                },
                database = new { dataSource, name = database },
                payload = payload.Length == 0 ? null : payload,
                entityBefore,
                error,
                stateAfter = state,
            });
        }
        catch (Exception ex)
        {
            files.Write("errors", $"[{DateTimeOffset.UtcNow:o}] STRUCTURED AUDIT WRITE FAILED for {context.Request.Path}: {ex}");
        }
    }

    private async Task<object?> CaptureDeletedEntityAsync(string section, string[] segments)
    {
        var idText = segments.FirstOrDefault(s => Guid.TryParse(s, out _));
        if (!Guid.TryParse(idText, out var id)) return null;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            if (section == "trainees")
                return await db.Bookings.AsNoTracking().Where(b => b.Id == id).Select(b => new
                {
                    entity = "Booking", b.Id, b.Name, b.Phone1, b.Phone2,
                    course = b.Course != null ? b.Course.Name : null,
                    group = b.Group != null ? b.Group.Name : null,
                    b.TotalPrice, b.PaidAmount, b.Remaining, status = b.Status.ToString(), b.BusinessDate,
                    b.WantsCert, b.CertFee, b.CertificateTypeId, b.CertName, b.CertEnrolledOn,
                    certificateStatus = b.CertificateStatus.ToString(),
                }).FirstOrDefaultAsync();
            if (section == "courses")
                return await db.Courses.AsNoTracking().Where(x => x.Id == id)
                    .Select(x => new { entity = "Course", x.Id, x.Name }).FirstOrDefaultAsync();
            if (section == "groups")
                return await db.Groups.AsNoTracking().Where(x => x.Id == id)
                    .Select(x => new { entity = "Group", x.Id, x.Name, x.CourseId }).FirstOrDefaultAsync();
            if (section == "transfer-methods")
                return await db.TransferMethods.AsNoTracking().Where(x => x.Id == id)
                    .Select(x => new { entity = "TransferMethod", x.Id, x.Name, x.Type }).FirstOrDefaultAsync();
        }
        catch (Exception ex)
        {
            files.Write("errors", $"[{DateTimeOffset.UtcNow:o}] PRE-DELETE SNAPSHOT FAILED for {section}/{id}: {ex.Message}");
        }
        return null;
    }

    private static string ActionOf(HttpContext context, string[] segments)
    {
        var method = context.Request.Method;
        var action = HttpMethods.IsPost(method) ? "create" : HttpMethods.IsDelete(method) ? "delete" : "update";
        var last = segments.Length > 0 ? segments[^1] : "";
        if (segments.Length > 1 && !Guid.TryParse(last, out _)) action = last; // withdraw / postpone / approve / …
        if (HttpMethods.IsDelete(method) && action == "certificate") action = "delete-certificate";
        return action;
    }

    private static string Line(HttpContext c, string section, int status, long ms)
    {
        var user = c.User.Identity?.Name ?? "anonymous";
        var fullName = c.User.FullName();
        return $"[{DateTime.Now:HH:mm:ss}] {c.Request.Method} {c.Request.Path} → {status} ({ms}ms) | {user}{(fullName.Length > 0 ? $" ({fullName})" : "")} | ip {c.Connection.RemoteIpAddress}";
    }

    private async Task SaveAuditAsync(HttpContext context, string section, string[] segments,
        int status, long ms, string payload, string? error)
    {
        try
        {
            var action = ActionOf(context, segments);
            var fullName = context.User.FullName();
            var role = context.User.FindFirstValue(ClaimTypes.Role) ?? "";
            // fresh scope: the request's own DbContext may hold failed/poisoned state
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            db.AuditLogs.Add(new AuditLog
            {
                UserId = context.User.Id(),
                Username = context.User.Identity?.Name ?? "",
                FullName = fullName,
                Role = role,
                Method = context.Request.Method,
                Path = context.Request.Path.Value ?? "",
                Section = section,
                Action = action,
                StatusCode = status,
                DurationMs = ms,
                Description = $"{(fullName.Length > 0 ? fullName : "anonymous")} ({role}) {action} {section} → {status}",
                Payload = payload.Length > 0 ? payload : null,
                Error = error,
                IpAddress = context.Connection.RemoteIpAddress?.ToString(),
            });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // the audit trail must never fail the request it describes
            files.Write("errors", $"[{DateTime.Now:HH:mm:ss}] AUDIT WRITE FAILED for {context.Request.Path}: {ex.Message}");
        }
    }
}
