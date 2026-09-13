using AcademyApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Infrastructure.Persistence;

public class AcademyDbContext(DbContextOptions<AcademyDbContext> options) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupInstallment> GroupInstallments => Set<GroupInstallment>();
    public DbSet<TransferMethod> TransferMethods => Set<TransferMethod>();
    public DbSet<CertificateType> CertificateTypes => Set<CertificateType>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingStatusChange> BookingStatusChanges => Set<BookingStatusChange>();
    public DbSet<BookingCsShare> BookingCsShares => Set<BookingCsShare>();
    public DbSet<InstallmentPayment> InstallmentPayments => Set<InstallmentPayment>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<DailyActualBalance> DailyActualBalances => Set<DailyActualBalance>();
    public DbSet<ManagerValidationDraft> ManagerValidationDrafts => Set<ManagerValidationDraft>();
    public DbSet<DeleteRequest> DeleteRequests => Set<DeleteRequest>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<CommissionSettlement> CommissionSettlements => Set<CommissionSettlement>();
    public DbSet<CommissionPayout> CommissionPayouts => Set<CommissionPayout>();
    public DbSet<CommissionSource> CommissionSources => Set<CommissionSource>();
    public DbSet<Income> Incomes => Set<Income>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // money precision across all decimals
        foreach (var prop in b.Model.GetEntityTypes()
                     .SelectMany(t => t.GetProperties())
                     .Where(p => p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?)))
        {
            prop.SetPrecision(18);
            prop.SetScale(2);
        }

        b.Entity<AppUser>(e =>
        {
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Username).HasMaxLength(64);
            e.Property(x => x.FullName).HasMaxLength(128);
            // Self-reference: SQL Server rejects SET NULL here ("may cause cycles or multiple
            // cascade paths"), so the FK does nothing on delete and DeleteUserEndpoint releases
            // the team members explicitly before removing their leader.
            e.HasOne(x => x.TeamLeader).WithMany()
                .HasForeignKey(x => x.TeamLeaderId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.TeamLeaderId);

            // Manager transfer methods assignment (many-to-many)
            e.HasMany(u => u.AssignedTransferMethods)
                .WithMany()
                .UsingEntity(j => j.ToTable("ManagerTransferMethods"));
        });

        b.Entity<Course>().HasIndex(x => x.Name).IsUnique();
        b.Entity<TransferMethod>().HasIndex(x => x.Name).IsUnique();
        b.Entity<CertificateType>().HasIndex(x => x.Name).IsUnique();

        b.Entity<Group>()
            .HasMany(x => x.Installments)
            .WithOne(x => x.Group!)
            .HasForeignKey(x => x.GroupId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Booking>(e =>
        {
            e.HasOne(x => x.Course).WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Group).WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.TransferMethod).WithMany().HasForeignKey(x => x.TransferMethodId).OnDelete(DeleteBehavior.SetNull);
            // certificate name stays snapshotted on the booking even if the catalog entry is deleted
            e.HasOne(x => x.CertificateType).WithMany().HasForeignKey(x => x.CertificateTypeId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Payments).WithOne(x => x.Booking).HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.StatusHistory).WithOne(x => x.Booking!).HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.CsShares).WithOne(x => x.Booking!).HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CertificateStatusNote).HasMaxLength(1000);
            e.HasIndex(x => x.BusinessDate);
            e.HasIndex(x => x.Status);
        });

        b.Entity<CommissionSettlement>(e =>
        {
            e.HasMany(x => x.Payouts).WithOne(x => x.Settlement!).HasForeignKey(x => x.SettlementId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Sources).WithOne(x => x.Settlement!).HasForeignKey(x => x.SettlementId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CreatedAt);
        });
        // a settled booking keeps its stamp; deleting a settlement would un-settle it, never delete it
        b.Entity<Booking>()
            .HasOne(x => x.CommissionSettlement).WithMany()
            .HasForeignKey(x => x.CommissionSettlementId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<Booking>().HasIndex(x => x.CommissionSettlementId);

        b.Entity<BookingCsShare>(e =>
        {
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => new { x.BookingId, x.UserId }).IsUnique(); // one share per user per booking
        });

        b.Entity<InstallmentPayment>().HasIndex(x => x.PaidOn);
        b.Entity<Expense>().HasIndex(x => x.Date);
        b.Entity<Income>().HasIndex(x => x.Date);
        b.Entity<AuditLog>(e =>
        {
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.Section);
            e.HasIndex(x => x.Username);
        });
        b.Entity<DailyActualBalance>().HasIndex(x => new { x.Date, x.MethodName }).IsUnique();
        b.Entity<ManagerValidationDraft>(e =>
        {
            e.HasIndex(x => new { x.FromDate, x.ToDate, x.TransferMethodId }).IsUnique();
            e.HasOne<TransferMethod>().WithMany().HasForeignKey(x => x.TransferMethodId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Setting>().HasKey(x => x.Key);
    }
}
