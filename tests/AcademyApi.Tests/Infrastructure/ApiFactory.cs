using AcademyApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AcademyApi.Tests.Infrastructure;

/// <summary>
/// Boots the real API (full HTTP + JWT + authorization pipeline) but swaps SQL Server for an
/// isolated in-memory database. A fresh instance per test ⇒ deterministic, independent state.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = "academy-test-" + Guid.NewGuid();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            var toRemove = services
                .Where(d =>
                    d.ServiceType == typeof(DbContextOptions<AcademyDbContext>) ||
                    d.ServiceType == typeof(AcademyDbContext) ||
                    (d.ServiceType.IsGenericType &&
                     d.ServiceType.GetGenericTypeDefinition() == typeof(DbContextOptions<>)))
                .ToList();
            foreach (var d in toRemove) services.Remove(d);

            services.AddDbContext<AcademyDbContext>(o =>
                o.UseInMemoryDatabase(_dbName)
                 .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics
                     .InMemoryEventId.TransactionIgnoredWarning)));
        });
    }

    /// <summary>
    /// The app seeds only what production needs (admin, CEO, certificate catalog). The demo fixture
    /// the tests exercise is layered on here, after the host has started and done its own seeding.
    /// </summary>
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        TestSeed.DemoAsync(db).GetAwaiter().GetResult();
        return host;
    }
}
