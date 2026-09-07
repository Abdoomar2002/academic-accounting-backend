using AcademyApi.Domain;

namespace AcademyApi.Features.Trainees;

public record TraineeDto(
    Guid Id,
    string Name,
    string Phone1,
    string? Phone2,
    Guid CourseId,
    string CourseName,
    Guid? GroupId,
    string? GroupName,
    string PayType,
    string Currency,
    decimal TotalPrice,
    decimal OriginalPrice,
    int DiscountPct,
    string? DiscountReason,
    bool WantsCert,
    decimal CertFee,
    decimal PaidAmount,
    decimal Remaining,
    string? InstallmentDueDate,
    string Status,
    string? StatusNote,
    Guid? TransferMethodId,
    string? TransferMethodName,
    string MarketerName,
    string? CsName,
    string? Notes,
    string? RowColor,
    string BusinessDate,
    string CreatedAt,
    Guid? AddedByUserId,
    string? AddedByName,
    decimal? RefundAmount,
    string? RefundMethodName,
    string? WithdrawStance,
    Guid? CertificateTypeId,
    string? CertName,
    List<CsShareDto> CsShares,
    string RegistrationType,
    bool IsRecordedTraining,
    /// <summary>True once this booking's commission has been paid out in a settlement run.</summary>
    bool CommissionPaid,
    /// <summary>Lead origin: "Normal" | "Ads" | "Page" | "Referrals".</summary>
    string LeadSource,
    string? TraineeSource,
    /// <summary>Day the certificate was added after registration (yyyy-MM-dd); null if it came with the booking.</summary>
    string? CertEnrolledOn,
    string CertificateStatus,
    string? CertificateStatusNote,
    string? CertificateStatusUpdatedAt);

public static class TraineeMapping
{
    public static TraineeDto ToDto(this Booking b, string? addedByName = null, string? refundMethodName = null,
        IReadOnlyDictionary<Guid, string>? userNames = null) => new(
        b.Id, b.Name, b.Phone1, b.Phone2, b.CourseId, b.Course?.Name ?? "", b.GroupId, b.Group?.Name,
        b.PayType.ToString(), b.Currency.ToString(), b.TotalPrice, b.OriginalPrice, b.DiscountPct, b.DiscountReason,
        b.WantsCert, b.CertFee, b.PaidAmount, b.Remaining, b.InstallmentDueDate, b.Status.ToString(), b.StatusNote,
        b.TransferMethodId, b.TransferMethod?.Name, b.MarketerName, b.CsName, b.Notes, b.RowColor,
        b.BusinessDate.ToString("yyyy-MM-dd"), b.CreatedAt.ToString("yyyy-MM-dd'T'HH:mm:ss"),
        b.AddedByUserId, addedByName, b.RefundAmount, refundMethodName, b.WithdrawStance,
        b.CertificateTypeId, b.CertName,
        CsShareLogic.ToDtos(b.CsShares, userNames ?? new Dictionary<Guid, string>()),
        b.RegistrationType.ToString(),
        b.IsRecordedTraining,
        b.CommissionSettlementId is not null,
        b.LeadSource.ToString(),
        b.TraineeSource,
        b.CertEnrolledOn?.ToString("yyyy-MM-dd"),
        b.CertificateStatus.ToString(),
        b.CertificateStatusNote,
        b.CertificateStatusUpdatedAt?.ToString("O"));
}
