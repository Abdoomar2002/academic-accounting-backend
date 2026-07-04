using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AcademyApi.Infrastructure.Persistence;

/// <summary>Used by `dotnet ef` so migrations don't execute the app's startup (migrate + seed) pipeline.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AcademyDbContext>
{
    public AcademyDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AcademyDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=AcademyDb;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;
        return new AcademyDbContext(options);
    }
}
