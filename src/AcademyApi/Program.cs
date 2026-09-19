using System.Text;
using AcademyApi.Common;
using AcademyApi.Infrastructure.Auth;
using AcademyApi.Infrastructure.Logging;
using AcademyApi.Infrastructure.Persistence;
using AcademyApi.Infrastructure.Realtime;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

// Captured so a startup DB failure is visible at /diag instead of taking the whole site down (503).
string? startupDbError = null;

try
{
    var builder = WebApplication.CreateBuilder(args);

    // ── Persistence (SQL Server) ──
    builder.Services.AddDbContext<AcademyDbContext>(o =>
        o.UseSqlServer(builder.Configuration.GetConnectionString("Default")));

    // ── Auth (JWT) ──
    var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
    // Refuse to start only if the key is genuinely unusable for HMAC-SHA256. Using the throwaway dev
    // key in Production is a warning, NOT a hard stop — a crash here would surface as an opaque 503.
    if (string.IsNullOrWhiteSpace(jwt.Key) || jwt.Key.Length < 16)
        throw new InvalidOperationException("Jwt:Key is missing or too short — configure a strong signing key.");
    if (builder.Environment.IsProduction() && jwt.Key.Contains("dev-only"))
        Console.Error.WriteLine("WARNING: running in Production with the throwaway dev JWT key — set a strong Jwt:Key.");

    builder.Services.AddSingleton(jwt);
    builder.Services.AddSingleton<JwtTokenService>();
    builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(o =>
        {
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwt.Issuer,
                ValidAudience = jwt.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            };
            // SignalR's browser transports (WebSockets/SSE) cannot send an Authorization header,
            // so the JWT arrives as ?access_token=… — accept it for hub paths only.
            o.Events = new JwtBearerEvents
            {
                OnMessageReceived = ctx =>
                {
                    var accessToken = ctx.Request.Query["access_token"];
                    if (!string.IsNullOrEmpty(accessToken) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        ctx.Token = accessToken;
                    return Task.CompletedTask;
                },
            };
        });
    builder.Services.AddAuthorization();

    // ── Realtime (SignalR) ──
    builder.Services.AddSignalR();

    // ── Logging + audit (per-section daily files & the AuditLogs table) ──
    builder.Services.AddSingleton<SectionFileLogger>();

    // ── CORS (Angular app) ──
    // Auth is via bearer tokens (no cookies), so allowing any origin is safe and avoids the app
    // breaking whenever it's reached from a different host (localhost, a LAN IP, or a tunnel).
    const string CorsPolicy = "spa";
    builder.Services.AddCors(o => o.AddPolicy(CorsPolicy, p => p
        .SetIsOriginAllowed(_ => true)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials())); // required by the SignalR browser client's negotiate request

    // ── Swagger (with bearer auth) ──
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(o =>
    {
        o.SwaggerDoc("v1", new OpenApiInfo { Title = "Academy API", Version = "v1" });
        o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "Paste the JWT returned by /api/auth/login",
        });
        o.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } },
                Array.Empty<string>()
            },
        });
    });

    var app = builder.Build();

    // ── Migrate + seed on startup ──
    // Wrapped so a database hiccup (unreachable host, permissions, timeout) is logged and surfaced at
    // /diag rather than crashing the process — which under IIS in-process hosting shows only a bare 503.
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        try
        {
            if (db.Database.IsSqlServer())
                await db.Database.MigrateAsync();
            else
                await db.Database.EnsureCreatedAsync();
            await DbSeeder.SeedAsync(db);
            logger.LogInformation("Startup database migrate + seed completed successfully.");
            var fileLogger = scope.ServiceProvider.GetRequiredService<SectionFileLogger>();
            var connection = db.Database.GetDbConnection();
            fileLogger.WriteJson("lifecycle", new
            {
                timestampUtc = DateTimeOffset.UtcNow,
                eventName = "application-started",
                environment = app.Environment.EnvironmentName,
                database = new { dataSource = connection.DataSource, name = connection.Database },
                migrations = await db.Database.GetAppliedMigrationsAsync(),
                state = new
                {
                    bookings = await db.Bookings.CountAsync(), users = await db.Users.CountAsync(),
                    courses = await db.Courses.CountAsync(), groups = await db.Groups.CountAsync(),
                    installments = await db.InstallmentPayments.CountAsync(),
                    auditRows = await db.AuditLogs.CountAsync(),
                },
            });
        }
        catch (Exception ex)
        {
            startupDbError = ex.ToString();
            logger.LogError(ex, "Startup database migrate/seed FAILED — the app will still start so the error is visible at /diag.");
            WriteLog("startup-db-error.log", ex.ToString());
        }
    }

    app.UseSwagger();
    app.UseSwaggerUI();
    app.UseCors(CorsPolicy);
    app.UseAuthentication();
    app.UseAuthorization();

    // ── Request logging + audit trail (files per section per day + AuditLogs rows) ──
    // After auth so the actor's name/role are available; before the endpoints so it wraps them.
    app.UseMiddleware<RequestAuditMiddleware>();

    // ── Realtime change broadcast ──
    // After ANY successful mutating /api request, notify every connected dashboard which area
    // changed. The topic is the first path segment after /api ("trainees", "expenses", "groups",
    // "installments", "financials", …) so new endpoints are covered automatically — no per-feature
    // wiring, and a failed request (4xx/5xx) broadcasts nothing.
    app.Use(async (context, next) =>
    {
            await next();

        var method = context.Request.Method;
        var isMutation = HttpMethods.IsPost(method) || HttpMethods.IsPut(method)
                         || HttpMethods.IsDelete(method) || HttpMethods.IsPatch(method);
        if (!isMutation || context.Response.StatusCode >= 300) return;
        if (!context.Request.Path.StartsWithSegments("/api", out var rest)) return;

        var segments = rest.Value?.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (segments.Length == 0) return;
        var topic = segments[0];
        if (topic == "auth") return; // logins are not data changes

        // Action: a trailing verb segment when present (…/{id}/withdraw, …/approve), else the HTTP verb.
        // Lets clients say WHAT happened ("سحب متدرباً") instead of a generic "something changed".
        var action = HttpMethods.IsPost(method) ? "create" : HttpMethods.IsDelete(method) ? "delete" : "update";
        var last = segments[^1];
        if (segments.Length > 1 && !Guid.TryParse(last, out _)) action = last;
        if (HttpMethods.IsDelete(method) && action == "certificate") action = "delete-certificate";
        // dry runs (e.g. /import/validate) change nothing — broadcasting would make every
        // dashboard re-fetch for no reason
        if (action == "validate") return;

        try
        {
            var hub = context.RequestServices.GetRequiredService<IHubContext<AcademyHub>>();
            // Actor identity lets clients skip self-notifications and credit the change to a person.
            await hub.Clients.All.SendAsync("dataChanged", topic, action,
                context.User.Id()?.ToString() ?? "", context.User.FullName());
        }
        catch
        {
            // a broadcast failure must never fail the request that already succeeded
        }
    });

    app.MapGet("/", () => Results.Redirect("/swagger"));

    // Lightweight diagnostics so deployment problems can be read from the live URL (remove once stable).
    app.MapGet("/diag", () => Results.Ok(new
    {
        status = startupDbError is null ? "ok" : "db-startup-failed",
        environment = app.Environment.EnvironmentName,
        serverTimeUtc = DateTimeOffset.UtcNow,
        dbProvider = "SqlServer",
        dbStartupError = startupDbError,
    }));

    app.MapFeatureEndpoints();
    app.MapHub<AcademyHub>("/hubs/academy").RequireAuthorization();

    app.Run();
}
catch (Exception fatal)
{
    // Last-resort capture: any failure before the host is listening (config, DI, the JWT guard, …).
    WriteLog("fatal-startup.log", fatal.ToString());
    throw;
}

// Best-effort file logging that must never itself throw (used during very early startup).
static void WriteLog(string file, string content)
{
    try
    {
        Directory.CreateDirectory("logs");
        File.AppendAllText(Path.Combine("logs", file), $"{DateTimeOffset.Now:o}\n{content}\n\n");
    }
    catch { /* swallow — logging must not crash startup */ }
}

/// <summary>Exposed so the integration test project can host the app via WebApplicationFactory.</summary>
public partial class Program;
