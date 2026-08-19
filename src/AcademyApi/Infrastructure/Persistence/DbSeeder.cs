using AcademyApi.Domain;
using AcademyApi.Infrastructure.Auth;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Infrastructure.Persistence;

/// <summary>Seeds an admin user + demo data (incl. a deliberately mismatched daily closing) when the DB is empty.</summary>
public static class DbSeeder
{
    public static async Task SeedAsync(AcademyDbContext db)
    {
        // Certificate catalog: runs even on already-seeded databases so upgrading installs get the
        // previous hard-coded certificate (350 EGP / 7 USD) as their first customizable entry.
        if (!await db.CertificateTypes.AnyAsync())
        {
            db.CertificateTypes.Add(new CertificateType { Name = "الشهادة الدولية", FeeEgp = 350, FeeUsd = 7 });
            await db.SaveChangesAsync();
        }

        if (await db.Users.AnyAsync()) return;

        var admin = new AppUser
        {
            Username = "admin",
            FullName = "المدير",
            Role = Role.Admin,
            PasswordHash = PasswordHasher.Hash("admin123"),
        };
        db.Users.Add(admin);

        // one seeded user per role (password = "<role>123") so every role can be exercised / tested
        db.Users.AddRange(
            new AppUser { Username = "ceo", FullName = "المدير العام", Role = Role.Ceo, PasswordHash = PasswordHasher.Hash("ceo123") });


        await db.SaveChangesAsync();
    }
}
