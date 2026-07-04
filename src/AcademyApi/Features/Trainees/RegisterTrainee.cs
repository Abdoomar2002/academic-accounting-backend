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
    string MarketerName,
    string? CsName,
    string? Notes,
    string? InstallmentDueDate);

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
            GroupId = req.GroupId,
            TransferMethodId = req.TransferMethodId,
            Currency = req.Currency,
            PayType = isPartial ? PayType.Installment : PayType.Full,
            TotalPrice = req.TotalPrice,
            OriginalPrice = req.TotalPrice,
            DiscountPct = req.DiscountPct,
            DiscountReason = req.DiscountReason,
            WantsCert = req.WantsCert,
            CertFee = req.CertFee,
            PaidAmount = paid,
            Remaining = remaining,
            InstallmentDueDate = isPartial ? req.InstallmentDueDate : null,
            Status = TraineeStatus.Active,
            MarketerName = req.MarketerName.Trim(),
            CsName = req.CsName,
            Notes = req.Notes,
            BusinessDate = DateOnly.FromDateTime(DateTime.Today),
            AddedByUserId = me.Id(),
        };
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        await db.Entry(booking).Reference(b => b.Course).LoadAsync();
        if (booking.GroupId is not null) await db.Entry(booking).Reference(b => b.Group).LoadAsync();
        if (booking.TransferMethodId is not null) await db.Entry(booking).Reference(b => b.TransferMethod).LoadAsync();
        var (users, methods) = await TraineeQuery.LookupsAsync(db);
        return Results.Created($"/api/trainees/{booking.Id}", TraineeQuery.ToDto(booking, users, methods));
    }
}
