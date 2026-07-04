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
