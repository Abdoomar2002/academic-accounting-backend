namespace AcademyApi.Domain;

public enum Role
{
    Cs = 0,
    Marketing = 1,
    Manager = 2,
    Admin = 3,
    Ceo = 4,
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
