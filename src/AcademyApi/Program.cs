using System.Text;
using AcademyApi.Common;
using AcademyApi.Infrastructure.Auth;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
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
        });
    builder.Services.AddAuthorization();

    // ── CORS (Angular app) ──
    // Auth is via bearer tokens (no cookies), so allowing any origin is safe and avoids the app
    // breaking whenever it's reached from a different host (localhost, a LAN IP, or a tunnel).
    const string CorsPolicy = "spa";
    builder.Services.AddCors(o => o.AddPolicy(CorsPolicy, p => p
        .SetIsOriginAllowed(_ => true)
        .AllowAnyHeader()
        .AllowAnyMethod()));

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
