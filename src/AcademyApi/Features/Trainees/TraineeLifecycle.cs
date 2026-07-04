using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

public record PostponeRequest(string Reason, string Stance);
public record ReassignRequest(Guid GroupId);
public record WithdrawRequest(string Stance, decimal? RefundAmount, Guid? RefundMethodId);

/// <summary>
/// Trainee Lifecycle state machine. Transitions are guarded so financial records stay intact:
/// Active → Postponed (frees the group seat, keeps payments) → Active (reassign) ; → Withdrawn (refund).
/// </summary>
public class PostponeTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/trainees/{id:guid}/postpone", async (Guid id, PostponeRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var b = await db.Bookings.FindAsync(id);
            if (b is null) return Results.NotFound();
            if (b.Status != TraineeStatus.Active)
                return Results.BadRequest(new { error = "لا يمكن التأجيل إلا لمتدرب حالي (Active)" });
            if (string.IsNullOrWhiteSpace(req.Reason)) return Results.BadRequest(new { error = "سبب التأجيل مطلوب" });

            TransitionHelper.Transition(db, b, TraineeStatus.Postponed, req.Reason, req.Stance, me.Id());
            b.StatusNote = req.Reason;
            b.GroupId = null; // free the seat in the active group; payments untouched
            await db.SaveChangesAsync();
            return Results.Ok(new { b.Id, status = b.Status.ToString() });
        }).RequireManager().WithTags("Trainees");
}

public class ReassignTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/trainees/{id:guid}/reassign", async (Guid id, ReassignRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var b = await db.Bookings.FindAsync(id);
            if (b is null) return Results.NotFound();
            if (b.Status != TraineeStatus.Postponed)
                return Results.BadRequest(new { error = "لا يمكن التسكين إلا لمتدرب مؤجل (Postponed)" });
            if (!await db.Groups.AnyAsync(g => g.Id == req.GroupId))
                return Results.BadRequest(new { error = "الجروب غير موجود" });

            TransitionHelper.Transition(db, b, TraineeStatus.Active, "إعادة تسكين في جروب", null, me.Id());
            b.GroupId = req.GroupId;
            b.StatusNote = null;
            await db.SaveChangesAsync();
            return Results.Ok(new { b.Id, status = b.Status.ToString(), b.GroupId });
        }).RequireManager().WithTags("Trainees");
}

public class WithdrawTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/trainees/{id:guid}/withdraw", async (Guid id, WithdrawRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var b = await db.Bookings.FindAsync(id);
            if (b is null) return Results.NotFound();
            if (b.Status == TraineeStatus.Withdrawn)
                return Results.BadRequest(new { error = "المتدرب منسحب بالفعل" });
            if (string.IsNullOrWhiteSpace(req.Stance)) return Results.BadRequest(new { error = "موقف المتدرب من السحب مطلوب" });
            if (req.RefundMethodId is not null && !await db.TransferMethods.AnyAsync(t => t.Id == req.RefundMethodId))
                return Results.BadRequest(new { error = "حساب الاسترداد غير موجود" });

            // The frontend always sends an explicit numeric refundAmount (including 0 for no refund).
            // Fallback to 0 (not b.PaidAmount) so a missing value is never silently treated as a
            // full refund — that would produce a wrong expense record and corrupt the daily sheet.
            var refund = req.RefundAmount ?? 0m;
            if (refund < 0)
                return Results.BadRequest(new { error = "مبلغ الاسترداد لا يمكن أن يكون بالسالب" });
            if (refund > b.PaidAmount)
                return Results.BadRequest(new { error = $"مبلغ الاسترداد ({refund}) أكبر من المبلغ المدفوع ({b.PaidAmount})" });
            var refundMethodId = req.RefundMethodId ?? b.TransferMethodId;
            // Money can only leave a real account; without one the outflow would land in the
            // "غير محدد" bucket and the refund account would never reconcile.
            if (refund > 0 && refundMethodId is null)
                return Results.BadRequest(new { error = "حساب الاسترداد مطلوب عند وجود مبلغ استرداد" });

            TransitionHelper.Transition(db, b, TraineeStatus.Withdrawn, "سحب المتدرب", req.Stance, me.Id());
            b.WithdrawStance = req.Stance;
            b.RefundAmount = refund;
            b.RefundMethodId = refundMethodId;

            // A refund is real cash leaving the academy, so it must be booked as an outflow on the
            // refund account for the withdrawal day — otherwise the daily closing never reflects it.
            if (refund > 0)
            {
                var refundMethodName = (await db.TransferMethods.FindAsync(b.RefundMethodId))?.Name ?? "";
                db.Expenses.Add(new Expense
                {
                    Type = RefundBookkeeping.ExpenseType,
                    Description = RefundBookkeeping.ExpenseDescription(b),
                    Amount = refund,
                    Currency = b.Currency,
                    TransferMethodId = b.RefundMethodId,
                    AccountName = refundMethodName,
                    Date = DateOnly.FromDateTime(DateTime.Today),
                    ByUserId = me.Id(),
                });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { b.Id, status = b.Status.ToString(), refund = b.RefundAmount });
        }).RequireManager().WithTags("Trainees");
}

/// <summary>
/// The refund expense written on withdrawal is the accounting mirror of Booking.RefundAmount.
/// Both sides must be created and removed together, or the daily closing drifts from reality.
/// </summary>
public static class RefundBookkeeping
{
    public const string ExpenseType = "استرداد";

    public static string ExpenseDescription(Booking b) => $"استرداد للمتدرب {b.Name}";

    /// <summary>
    /// Removes the expense row that mirrors this booking's withdrawal refund (if any).
    /// Must be called before deleting a booking; otherwise the refund outflow stays on the books
    /// while the booking's incoming payment disappears, leaving a phantom deficit on the account.
    /// Matches on type + description + amount + method (Expense has no BookingId column) and
    /// removes a single row, since two trainees may share a name.
    /// </summary>
    public static async Task RemoveRefundExpenseAsync(AcademyDbContext db, Booking b)
    {
        if (b.RefundAmount is not > 0) return;
        var description = ExpenseDescription(b);
        var match = await db.Expenses
            .Where(e => e.Type == ExpenseType
                        && e.Description == description
                        && e.Amount == b.RefundAmount
                        && e.TransferMethodId == b.RefundMethodId)
            .OrderByDescending(e => e.CreatedAt)
            .FirstOrDefaultAsync();
        if (match is not null) db.Expenses.Remove(match);
    }
}

internal static class TransitionHelper
{
    public static void Transition(AcademyDbContext db, Booking b, TraineeStatus to, string reason, string? stance, Guid? by)
    {
        db.BookingStatusChanges.Add(new BookingStatusChange
        {
            BookingId = b.Id,
            FromStatus = b.Status,
            ToStatus = to,
            Reason = reason,
            Stance = stance,
            ChangedByUserId = by,
        });
        b.Status = to;
    }
}
