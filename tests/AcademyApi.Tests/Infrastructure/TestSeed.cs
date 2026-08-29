using AcademyApi.Domain;
using AcademyApi.Infrastructure.Auth;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Tests.Infrastructure;

/// <summary>
/// The fixture every integration test runs against: one user per role, a course + group, the four
/// payment accounts, and a day of demo money movement (including a deliberately mismatched account
/// so reconciliation warnings can be exercised).
/// <para>
/// This used to live in the application's own seeder, until a real deployment needed a database
/// that starts empty. Production now seeds only what a live academy actually needs (the admin,
/// the CEO and the certificate catalog), and the test fixture lives here — where changing it
/// cannot put demo trainees in front of a customer.
/// </para>
/// </summary>
public static class TestSeed
{
    public static async Task DemoAsync(AcademyDbContext db)
    {
        if (await db.Courses.AnyAsync()) return; // already seeded for this database

        var admin = await db.Users.FirstAsync(u => u.Username == "admin");

        // one user per role (password = "<role>123") so every role can be exercised end to end
        db.Users.AddRange(
            new AppUser { Username = "manager", FullName = "الإداري", Role = Role.Manager, PasswordHash = PasswordHasher.Hash("manager123") },
            new AppUser { Username = "marketing", FullName = "مدير التسويق", Role = Role.Marketing, PasswordHash = PasswordHasher.Hash("marketing123") },
            new AppUser { Username = "cs", FullName = "خدمة العملاء", Role = Role.Cs, PasswordHash = PasswordHasher.Hash("cs123") });

        var vc = new TransferMethod { Name = "فودافون كاش", Type = "محفظة إلكترونية", Category = PaymentCategory.EWallet };
        var insta = new TransferMethod { Name = "انستاباي", Type = "إنستاباي", Category = PaymentCategory.EWallet };
        var cib = new TransferMethod { Name = "CIB", Type = "حساب بنكي", Category = PaymentCategory.Bank };
        var bm = new TransferMethod { Name = "بنك مصر", Type = "حساب بنكي", Category = PaymentCategory.Bank };
        db.TransferMethods.AddRange(vc, insta, cib, bm);

        var course = new Course { Name = "دبلومة المحاسبة المالية", PriceEgp = 5000, PriceUsd = 120 };
        db.Courses.Add(course);
        var group = new Group
        {
            Course = course,
            Name = "G01",
            Schedule = "السبت والثلاثاء 5م",
            ManagerName = "أحمد علي",
            ManagerPhone = "01000000000",
            Lecturer = "د. محمد",
            IncludesCert = true,
            Installments = { new GroupInstallment { DueDateLabel = "15 يوليو", Amount = 2000 } },
        };
        db.Groups.Add(group);

        var today = DateOnly.FromDateTime(DateTime.Today);
        Booking MkBooking(string name, TransferMethod tm, decimal paid, decimal total) => new()
        {
            Name = name,
            Phone1 = "0100" + Random.Shared.Next(1000, 9999),
            Course = course,
            Group = group,
            TransferMethod = tm,
            PayType = paid >= total ? PayType.Full : PayType.Installment,
            Currency = Currency.Egp,
            TotalPrice = total,
            OriginalPrice = total,
            PaidAmount = paid,
            Remaining = Math.Max(0, total - paid),
            InstallmentDueDate = paid < total ? "15 يوليو" : null,
            Status = TraineeStatus.Active,
            MarketerName = "منى",
            CsName = "المدير",
            BusinessDate = today,
            AddedByUserId = admin.Id,
        };

        db.Bookings.AddRange(
            MkBooking("سارة محمود", vc, 3000, 5000),
            MkBooking("خالد إبراهيم", insta, 5000, 5000),
            MkBooking("مريم سعيد", cib, 2000, 4000),
            MkBooking("يوسف عادل", bm, 4000, 5000));

        db.InstallmentPayments.AddRange(
            new InstallmentPayment { TraineeName = "سارة محمود", CourseName = course.Name, TransferMethodId = vc.Id, TransferMethodName = vc.Name, Amount = 1000, Currency = Currency.Egp, PaidOn = today, ByUserId = admin.Id },
            new InstallmentPayment { TraineeName = "خالد إبراهيم", CourseName = course.Name, TransferMethodId = insta.Id, TransferMethodName = insta.Name, Amount = 1500, Currency = Currency.Egp, PaidOn = today, ByUserId = admin.Id });

        db.Expenses.AddRange(
            new Expense { Type = "إيجار", Description = "إيجار المقر", Amount = 1000, Currency = Currency.Egp, TransferMethodId = cib.Id, AccountName = cib.Name, Date = today, ByUserId = admin.Id },
            new Expense { Type = "أجور موظفين", Description = "مرتبات", Amount = 2000, Currency = Currency.Egp, TransferMethodId = bm.Id, AccountName = bm.Name, Date = today, ByUserId = admin.Id });

        // Vodafone Cash matches its system balance (3000 + 1000 = 4000); Instapay is deliberately short
        // (system 5000 + 1500 = 6500, actual 6000) → a -500 deficit to demonstrate the reconciliation warning.
        db.DailyActualBalances.AddRange(
            new DailyActualBalance { Date = today, MethodName = vc.Name, Amount = 4000 },
            new DailyActualBalance { Date = today, MethodName = insta.Name, Amount = 6000 });

        await db.SaveChangesAsync();
    }
}
