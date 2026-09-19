namespace AcademyApi.Domain;

public class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = "";
    public string FullName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public Role Role { get; set; }
    public string? Phone { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// The team leader this customer-service user reports to (null = not on a team).
    /// Grants the leader read visibility of this user's registrations and an override on them.
    /// </summary>
    public Guid? TeamLeaderId { get; set; }
    public AppUser? TeamLeader { get; set; }

    /// <summary>
    /// This user's starting monthly salary. It is only the default figure the month-end
    /// settlement is pre-filled with — the admin/CEO can raise or lower it (even below zero,
    /// for a net deduction) for the month actually being paid. 0 = no salary.
    /// </summary>
    public decimal MonthlySalary { get; set; }

    // Manager-specific: Transfer methods assigned to this manager (for cash validation)
    public List<TransferMethod> AssignedTransferMethods { get; set; } = new List<TransferMethod>();
}

public class Course
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public decimal? PriceEgp { get; set; }
    public decimal? PriceUsd { get; set; }
    public ICollection<Group> Groups { get; set; } = new List<Group>();
}

public class TransferMethod
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public PaymentCategory Category { get; set; }

    /// <summary>
    /// Money the account already held when it was added to the system. Captured once at creation
    /// and never editable afterwards — changing an opening balance would silently rewrite every
    /// balance and reconciliation that has already been signed off.
    /// </summary>
    public decimal InitialBalance { get; set; }
}

/// <summary>
/// An international certificate the academy offers (e.g. Cambridge, IBDL), with its default fee
/// per currency. Managed by the admin; chosen per trainee at registration instead of the old
/// single hard-coded certificate.
/// </summary>
public class CertificateType
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public decimal FeeEgp { get; set; }
    public decimal FeeUsd { get; set; }
}

public class Group
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CourseId { get; set; }
    public Course? Course { get; set; }
    public string Name { get; set; } = "";
    public string? Schedule { get; set; }
    public string? ManagerName { get; set; }
    public string? ManagerPhone { get; set; }
    public string? Lecturer { get; set; }
    public bool IncludesCert { get; set; }
    public ICollection<GroupInstallment> Installments { get; set; } = new List<GroupInstallment>();
}

/// <summary>An installment due-date template attached to a group (date label is human text, e.g. "15 يوليو").</summary>
public class GroupInstallment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GroupId { get; set; }
    public Group? Group { get; set; }
    public string DueDateLabel { get; set; } = "";
    public decimal Amount { get; set; }
}

public class Booking
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Phone1 { get; set; } = "";
    public string? Phone2 { get; set; }

    public Guid CourseId { get; set; }
    public Course? Course { get; set; }
    public Guid? GroupId { get; set; }
    public Group? Group { get; set; }
    public Guid? TransferMethodId { get; set; }
    public TransferMethod? TransferMethod { get; set; }

    public PayType PayType { get; set; }
    public Currency Currency { get; set; }
    public decimal TotalPrice { get; set; }
    public decimal OriginalPrice { get; set; }
    public int DiscountPct { get; set; }
    public string? DiscountReason { get; set; }
    public bool WantsCert { get; set; }
    public decimal CertFee { get; set; }
    public Guid? CertificateTypeId { get; set; }
    public CertificateType? CertificateType { get; set; }
    /// <summary>Certificate name snapshot at registration time — survives later catalog renames/deletes.</summary>
    public string? CertName { get; set; }

    /// <summary>Operational follow-up state, independent of the trainee/course lifecycle.</summary>
    public CertificateStatus CertificateStatus { get; set; } = AcademyApi.Domain.CertificateStatus.Pending;
    public string? CertificateStatusNote { get; set; }
    public DateTimeOffset? CertificateStatusUpdatedAt { get; set; }

    /// <summary>
    /// Set only when the certificate was added AFTER registration. The money is then received on
    /// that day, not on the registration day, so the payment is booked against this date instead
    /// of <see cref="BusinessDate"/>. Null = the certificate was part of the original registration.
    /// </summary>
    public DateOnly? CertEnrolledOn { get; set; }
    /// <summary>
    /// Exact receipt created when a certificate is added after registration. Keeping its id avoids
    /// confusing an ordinary course installment for the certificate receipt when enrollment is deleted.
    /// Legacy rows may be null and are matched by their certificate receipt metadata instead.
    /// </summary>
    public Guid? CertificatePaymentId { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal Remaining { get; set; }

    /// <summary>Required when PayType = Installment (the business rule: partial payment needs a due date).</summary>
    public string? InstallmentDueDate { get; set; }

    public TraineeStatus Status { get; set; } = TraineeStatus.Active;
    public string? StatusNote { get; set; }
    /// <summary>Enrollment kind: current group / old group / recorded lectures.</summary>
    public RegistrationType RegistrationType { get; set; } = RegistrationType.Current;

    /// <summary>Whether this trainee receives the course training as recorded material.</summary>
    public bool IsRecordedTraining { get; set; }

    /// <summary>Where this trainee came from (page / ads / referrals / walk-in) — affects the salaried fee.</summary>
    public LeadSource LeadSource { get; set; } = LeadSource.Normal;
    public string? TraineeSource { get; set; }

    // Withdrawal / refund bookkeeping
    public decimal? RefundAmount { get; set; }
    public Guid? RefundMethodId { get; set; }
    public string? WithdrawStance { get; set; }

    public string MarketerName { get; set; } = "";
    public string? CsName { get; set; }
    public string? Notes { get; set; }

    /// <summary>
    /// Set once this booking's commission has been paid out. Null = commission still owed.
    /// Drives dashboard visibility (settled bookings are admin/CEO-only) and stops the booking
    /// from counting toward the next payout run.
    /// </summary>
    public Guid? CommissionSettlementId { get; set; }
    public CommissionSettlement? CommissionSettlement { get; set; }

    /// <summary>Optional row highlight colour chosen in the trainees table (cosmetic, persisted server-side).</summary>
    public string? RowColor { get; set; }

    public DateOnly BusinessDate { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? AddedByUserId { get; set; }

    public ICollection<InstallmentPayment> Payments { get; set; } = new List<InstallmentPayment>();
    public ICollection<BookingStatusChange> StatusHistory { get; set; } = new List<BookingStatusChange>();
    public ICollection<BookingCsShare> CsShares { get; set; } = new List<BookingCsShare>();
}

/// <summary>
/// A booking can be shared by several customer-service users. Each percentage independently
/// drives that user's dashboard visibility and incentive credit; the maximum total is assignee-count × 100%.
/// </summary>
public class BookingCsShare
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Booking? Booking { get; set; }
    public Guid UserId { get; set; }
    public AppUser? User { get; set; }
    public decimal Percent { get; set; }
}

public class BookingStatusChange
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Booking? Booking { get; set; }
    public TraineeStatus FromStatus { get; set; }
    public TraineeStatus ToStatus { get; set; }
    public string? Reason { get; set; }
    public string? Stance { get; set; }
    public Guid? ChangedByUserId { get; set; }
    public DateTimeOffset ChangedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class InstallmentPayment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? BookingId { get; set; }
    public Booking? Booking { get; set; }
    public string TraineeName { get; set; } = "";
    public string? Phone { get; set; }
    public string? CourseName { get; set; }
    public Guid? TransferMethodId { get; set; }
    public string? TransferMethodName { get; set; }
    public decimal Amount { get; set; }
    public Currency Currency { get; set; }
    public DateOnly PaidOn { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ByUserId { get; set; }
    public string? Note { get; set; }
}

public class Expense
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Type { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public Currency Currency { get; set; }
    public Guid? TransferMethodId { get; set; }
    public string AccountName { get; set; } = "";
    public DateOnly Date { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ByUserId { get; set; }
}

public class Income
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Type { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public Currency Currency { get; set; }
    public Guid? TransferMethodId { get; set; }
    public string AccountName { get; set; } = "";
    public DateOnly Date { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ByUserId { get; set; }
}

/// <summary>Manually-entered actual wallet/bank balance for a day, used by the daily-closing reconciliation.</summary>
public class DailyActualBalance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateOnly Date { get; set; }
    public string MethodName { get; set; } = "";
    public decimal Amount { get; set; }
}

/// <summary>
/// A shared, unapproved manager reconciliation amount for one date range and transfer method.
/// Unlike DailyActualBalance, this must not affect official closing results.
/// </summary>
public class ManagerValidationDraft
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateOnly FromDate { get; set; }
    public DateOnly ToDate { get; set; }
    public Guid TransferMethodId { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Generic key/value app setting (e.g. "branding" → JSON blob), so the browser stores nothing but the token.</summary>
public class Setting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One end-of-period commission payout run ("تصفية العمولات"): the academy pays everyone their
/// accrued commission at once, taking the cash out of one or more accounts. Every booking it
/// covers is stamped with its id, which both settles that booking's commission and hides it
/// from the day-to-day dashboards (admin/CEO keep seeing it for review).
/// </summary>
public class CommissionSettlement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateOnly BusinessDate { get; set; }
    public Guid? ByUserId { get; set; }
    public string ByName { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>Total commission paid out in this run (= sum of payouts = sum of sources).</summary>
    public decimal TotalAmount { get; set; }
    /// <summary>How many bookings this run settled (for the history view).</summary>
    public int BookingCount { get; set; }

    public ICollection<CommissionPayout> Payouts { get; set; } = new List<CommissionPayout>();
    public ICollection<CommissionSource> Sources { get; set; } = new List<CommissionSource>();
}

/// <summary>What one participant received in a settlement run.</summary>
public class CommissionPayout
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SettlementId { get; set; }
    public CommissionSettlement? Settlement { get; set; }
    public Guid UserId { get; set; }
    public string UserName { get; set; } = "";
    /// <summary>Booking credit earned (fractional when a booking was split between CS users).</summary>
    public decimal BookingCount { get; set; }
    /// <summary>Earned from registrations (fees + tier bonus) — computed, never client-supplied.</summary>
    public decimal Commission { get; set; }
    /// <summary>Salary actually paid for this period; may be negative when deductions exceed it.</summary>
    public decimal Salary { get; set; }
    /// <summary>What was paid = <see cref="Commission"/> + <see cref="Salary"/>.</summary>
    public decimal Amount { get; set; }
}

/// <summary>Which account the cash came out of, and how much (a run may drain several).</summary>
public class CommissionSource
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SettlementId { get; set; }
    public CommissionSettlement? Settlement { get; set; }
    public Guid? TransferMethodId { get; set; }
    public string MethodName { get; set; } = "";
    public decimal Amount { get; set; }
    /// <summary>Balance the account held at the moment of settlement (kept for the audit trail).</summary>
    public decimal BalanceBefore { get; set; }
}

/// <summary>
/// Developer-facing audit trail: one row per mutating API request (who did what, when, with
/// which payload, and how it ended). Deliberately has NO UI — query the table directly.
/// </summary>
public class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UserId { get; set; }
    public string Username { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Role { get; set; } = "";
    public string Method { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>Feature area = first /api path segment ("trainees", "expenses", …).</summary>
    public string Section { get; set; } = "";
    /// <summary>Verb: create / update / delete or the specific sub-action (withdraw, postpone, approve…).</summary>
    public string Action { get; set; } = "";
    public int StatusCode { get; set; }
    public long DurationMs { get; set; }
    /// <summary>One-line human summary: "الإداري (Manager) withdraw trainees → 200".</summary>
    public string Description { get; set; } = "";
    /// <summary>Request body JSON (passwords redacted, truncated). Login bodies are never captured.</summary>
    public string? Payload { get; set; }
    public string? Error { get; set; }
    public string? IpAddress { get; set; }
}

public class DeleteRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EntityKind { get; set; } = "booking";
    public Guid TargetId { get; set; }
    public string TraineeName { get; set; } = "";
    public string? CourseName { get; set; }
    public string Reason { get; set; } = "";
    public Guid? RequestedByUserId { get; set; }
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}
