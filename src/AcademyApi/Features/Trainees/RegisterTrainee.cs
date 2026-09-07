using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

public record RegisterTraineeRequest(
    string Name,
    string Phone1,
    string? Phone2,
    Guid CourseId,
    Guid? GroupId,
    Guid? TransferMethodId,
    Currency Currency,
    decimal TotalPrice,
    decimal PaidAmount,
    int DiscountPct,
    string? DiscountReason,
    bool WantsCert,
    decimal CertFee,
    Guid? CertificateTypeId,
    string MarketerName,
    string? CsName,
    string? Notes,
    string? InstallmentDueDate,
    List<CsShareInput>? CsShares,
    RegistrationType? RegistrationType,
    bool IsRecordedTraining,
    /// <summary>Lead origin: 0 = walk-in, 1 = ads, 2 = page, 3 = referrals.</summary>
    LeadSource? LeadSource,
    string? TraineeSource,
    /// <summary>Register the trainee straight into the postponed record (no live group seat).</summary>
    bool? Postponed,
    /// <summary>Reason, required when <see cref="Postponed"/> is true.</summary>
    string? StatusNote);

/// <summary>
/// Registration & Installment domain rule: when the amount paid is less than the
/// total cost, the booking is an installment plan and an installment due date is mandatory.
/// </summary>
public class RegisterTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/trainees", Handle).RequireAnyUser().WithTags("Trainees");

    private static async Task<IResult> Handle(RegisterTraineeRequest req, AcademyDbContext db, ClaimsPrincipal me)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "اسم المتدرب مطلوب" });
        if (string.IsNullOrWhiteSpace(req.Phone1)) return Results.BadRequest(new { error = "رقم الموبايل مطلوب" });
        if (string.IsNullOrWhiteSpace(req.MarketerName)) return Results.BadRequest(new { error = "اسم المسوق مطلوب" });
        if (!await db.Courses.AnyAsync(c => c.Id == req.CourseId)) return Results.BadRequest(new { error = "الكورس غير موجود" });
        if (req.TotalPrice <= 0) return Results.BadRequest(new { error = "السعر الإجمالي مطلوب" });

        // certificate choice comes from the admin-managed catalog; the name is snapshotted
        CertificateType? cert = null;
        if (req.CertificateTypeId is not null)
        {
            cert = await db.CertificateTypes.FindAsync(req.CertificateTypeId);
            if (cert is null) return Results.BadRequest(new { error = "الشهادة الدولية المختارة غير موجودة" });
        }

        // CS assignment: total 100% through assignee-count × 100%, or default = registering user at 100%
        var (shares, shareError) = await CsShareLogic.BuildAsync(db, req.CsShares, me.Id());
        if (shareError is not null) return Results.BadRequest(new { error = shareError });
        var teamUserIds = await TeamLeaderScope.UserIdsAsync(db, me);
        if (teamUserIds is not null && shares!.Any(s => !teamUserIds.Contains(s.UserId)))
            return Results.BadRequest(new { error = "يمكن لقائد الفريق توزيع التسجيل على أعضاء فريقه فقط" });

        // Registering straight into the postponed record. This is a property of the NEW booking,
        // so any user who may register may do it — unlike postponing an EXISTING trainee, which
        // stays manager-only. Doing it here (instead of register-then-postpone) also means the
        // trainee is never briefly Active, and a CS user can't end up with a half-applied state.
        var startPostponed = req.Postponed == true;
        if (startPostponed && string.IsNullOrWhiteSpace(req.StatusNote))
            return Results.BadRequest(new { error = "سبب التأجيل مطلوب" });

        var paid = req.PaidAmount;
        var remaining = Math.Max(0, req.TotalPrice - paid);
        var isPartial = remaining > 0;

        // ── core business rule ──
        if (isPartial && string.IsNullOrWhiteSpace(req.InstallmentDueDate))
            return Results.BadRequest(new { error = "الدفع جزئي — يجب تحديد موعد القسط (Installment Due Date)" });

        var booking = new Booking
        {
            Name = req.Name.Trim(),
            Phone1 = req.Phone1.Trim(),
            Phone2 = req.Phone2?.Trim(),
            CourseId = req.CourseId,
            GroupId = startPostponed ? null : req.GroupId, // a postponed trainee holds no group seat
            TransferMethodId = req.TransferMethodId,
            Currency = req.Currency,
            PayType = isPartial ? PayType.Installment : PayType.Full,
            TotalPrice = req.TotalPrice,
            OriginalPrice = req.TotalPrice,
            DiscountPct = req.DiscountPct,
            DiscountReason = req.DiscountReason,
            WantsCert = req.WantsCert || cert is not null,
            CertFee = req.CertFee,
            CertificateTypeId = cert?.Id,
            CertName = cert?.Name,
            PaidAmount = paid,
            Remaining = remaining,
            InstallmentDueDate = isPartial ? req.InstallmentDueDate : null,
            Status = startPostponed ? TraineeStatus.Postponed : TraineeStatus.Active,
            StatusNote = startPostponed ? req.StatusNote!.Trim() : null,
            RegistrationType = req.RegistrationType ?? RegistrationType.Current,
            IsRecordedTraining = req.IsRecordedTraining,
            LeadSource = req.LeadSource ?? LeadSource.Normal,
            TraineeSource = string.IsNullOrWhiteSpace(req.TraineeSource) ? null : req.TraineeSource.Trim(),
            MarketerName = req.MarketerName.Trim(),
            Notes = req.Notes,
            BusinessDate = DateOnly.FromDateTime(DateTime.Today),
            AddedByUserId = me.Id(),
            CsShares = shares!,
        };
        if (CertificateFollowUp.IsEnrolled(booking))
            CertificateFollowUp.Start(booking);
        var (users, methods) = await TraineeQuery.LookupsAsync(db);
        // CsName is derived from the split so every legacy display (tables/CSV/invoice) stays right
        booking.CsName = CsShareLogic.DisplayName(booking.CsShares, users);
        db.Bookings.Add(booking);

        // Same history trail the postpone endpoint writes, so the record's story is complete
        // whether it was postponed at registration or later.
        if (startPostponed)
            db.BookingStatusChanges.Add(new BookingStatusChange
            {
                BookingId = booking.Id,
                FromStatus = TraineeStatus.Active,
                ToStatus = TraineeStatus.Postponed,
                Reason = booking.StatusNote,
                Stance = "مؤجل عند التسجيل",
                ChangedByUserId = me.Id(),
            });

        await db.SaveChangesAsync();

        await db.Entry(booking).Reference(b => b.Course).LoadAsync();
        if (booking.GroupId is not null) await db.Entry(booking).Reference(b => b.Group).LoadAsync();
        if (booking.TransferMethodId is not null) await db.Entry(booking).Reference(b => b.TransferMethod).LoadAsync();
        return Results.Created($"/api/trainees/{booking.Id}", TraineeQuery.ToDto(booking, users, methods));
    }
}
