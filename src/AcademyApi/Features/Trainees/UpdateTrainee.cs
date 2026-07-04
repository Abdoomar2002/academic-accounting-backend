using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

/// <summary>
/// Edits an existing booking. The frontend form sends the whole editable record; the backend recomputes
/// the derived money fields (Remaining / PayType) so that logic never lives on the client.
/// </summary>
public record UpdateTraineeRequest(
    string? Name,
    string? Phone1,
    string? Phone2,
    Guid? CourseId,
    Guid? GroupId,
    Guid? TransferMethodId,
    Currency? Currency,
    decimal? TotalPrice,
    decimal? OriginalPrice,
    int? DiscountPct,
    string? DiscountReason,
    bool? WantsCert,
    decimal? CertFee,
    decimal? PaidAmount,
    string? InstallmentDueDate,
    string? MarketerName,
    string? CsName,
    string? Notes,
    string? RowColor,
    Guid? AddedByUserId);

public class UpdateTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/trainees/{id:guid}", async (Guid id, UpdateTraineeRequest req, AcademyDbContext db) =>
        {
            var b = await db.Bookings.FindAsync(id);
            if (b is null) return Results.NotFound();

            if (req.CourseId is { } cid)
            {
                if (!await db.Courses.AnyAsync(c => c.Id == cid)) return Results.BadRequest(new { error = "الكورس غير موجود" });
                b.CourseId = cid;
            }
            if (!string.IsNullOrWhiteSpace(req.Name)) b.Name = req.Name.Trim();
            if (req.Phone1 is not null) b.Phone1 = req.Phone1.Trim();
            if (req.Phone2 is not null) b.Phone2 = string.IsNullOrWhiteSpace(req.Phone2) ? null : req.Phone2.Trim();
            if (req.GroupId is not null) b.GroupId = req.GroupId == Guid.Empty ? null : req.GroupId;
            if (req.TransferMethodId is not null) b.TransferMethodId = req.TransferMethodId == Guid.Empty ? null : req.TransferMethodId;
            if (req.Currency is { } cur) b.Currency = cur;
            if (req.OriginalPrice is { } op) b.OriginalPrice = op;
            if (req.DiscountPct is { } dp) b.DiscountPct = dp;
            if (req.DiscountReason is not null) b.DiscountReason = req.DiscountReason;
            if (req.WantsCert is { } wc) b.WantsCert = wc;
            if (req.CertFee is { } cf) b.CertFee = cf;
            if (req.MarketerName is not null && !string.IsNullOrWhiteSpace(req.MarketerName)) b.MarketerName = req.MarketerName.Trim();
            if (req.CsName is not null) b.CsName = req.CsName;
            if (req.Notes is not null) b.Notes = req.Notes;
            if (req.RowColor is not null) b.RowColor = string.IsNullOrWhiteSpace(req.RowColor) ? null : req.RowColor;
            if (req.AddedByUserId is not null) b.AddedByUserId = req.AddedByUserId == Guid.Empty ? null : req.AddedByUserId;
            if (req.InstallmentDueDate is not null) b.InstallmentDueDate = req.InstallmentDueDate;

            if (req.TotalPrice is { } tp) b.TotalPrice = tp;
            if (req.PaidAmount is { } pa) b.PaidAmount = pa;

            // recompute derived money fields server-side
            b.Remaining = Math.Max(0, b.TotalPrice - b.PaidAmount);
            b.PayType = b.Remaining > 0 ? PayType.Installment : PayType.Full;
            if (b.PayType == PayType.Installment && string.IsNullOrWhiteSpace(b.InstallmentDueDate))
                return Results.BadRequest(new { error = "الدفع جزئي — يجب تحديد موعد القسط" });
            if (b.PayType == PayType.Full) b.InstallmentDueDate = null;

            await db.SaveChangesAsync();

            await db.Entry(b).Reference(x => x.Course).LoadAsync();
            if (b.GroupId is not null) await db.Entry(b).Reference(x => x.Group).LoadAsync();
            if (b.TransferMethodId is not null) await db.Entry(b).Reference(x => x.TransferMethod).LoadAsync();
            var (users, methods) = await TraineeQuery.LookupsAsync(db);
            return Results.Ok(TraineeQuery.ToDto(b, users, methods));
        }).RequireManager().WithTags("Trainees");
}

public class DeleteTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/trainees/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var b = await db.Bookings.FindAsync(id);
            if (b is null) return Results.NotFound();
            // detach standalone installment rows (they keep their own trainee snapshot) before removing the booking
            var linked = await db.InstallmentPayments.Where(p => p.BookingId == id).ToListAsync();
            foreach (var p in linked) p.BookingId = null;
            // a withdrawn booking's refund expense must go with it, or the outflow stays on the books
            await RefundBookkeeping.RemoveRefundExpenseAsync(db, b);
            db.Bookings.Remove(b);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Trainees");
}
