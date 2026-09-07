namespace AcademyApi.Domain;

public enum Role
{
    Cs = 0,
    Marketing = 1,
    Manager = 2,
    Admin = 3,
    Ceo = 4,
    /// <summary>
    /// Leads a group of customer-service users: sees everything his team registers (read-only)
    /// and earns an override on their bookings. Appended — existing values must never shift.
    /// </summary>
    TeamLeader = 5,
    /// <summary>
    /// Customer service on a salaried package: a fixed monthly salary plus a per-booking fee that
    /// depends on where the lead came from (page leads pay less than ads, referrals, or walk-in).
    /// </summary>
    SalariedCs = 6,
}

/// <summary>Where the trainee came from — drives the salaried package's per-booking fee.</summary>
public enum LeadSource
{
    /// <summary>Walk-in / direct registration.</summary>
    Normal = 0,
    Ads = 1,
    /// <summary>Came through the academy's own page, so it earns the reduced fee.</summary>
    Page = 2,
    /// <summary>Came through a referral or recommendation.</summary>
    Referrals = 3,
}

public enum PayType
{
    Full = 0,
    Installment = 1,
}

/// <summary>Trainee lifecycle states. Transitions are guarded by the trainee slices.</summary>
public enum TraineeStatus
{
    Active = 0,
    Postponed = 1,
    Withdrawn = 2,
}

/// <summary>The operational follow-up state of an international certificate request.</summary>
public enum CertificateStatus
{
    Pending = 0,
    Processing = 1,
    Ready = 2,
    Received = 3,
    Cancelled = 4,
}

/// <summary>
/// How the trainee enrolled — orthogonal to the lifecycle status: a normal current group,
/// an old (already started/finished) group, or recorded lectures with no live group.
/// </summary>
public enum RegistrationType
{
    Current = 0,
    OldGroup = 1,
    Recorded = 2,
}

public enum Currency
{
    Egp = 0,
    Usd = 1,
    Eur = 2,
}

public enum PaymentCategory
{
    EWallet = 0,
    Bank = 1,
    Cash = 2,
    Other = 3,
}
