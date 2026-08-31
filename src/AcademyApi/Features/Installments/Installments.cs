using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Installments;

public record RecordInstallmentRequest(Guid? BookingId, string TraineeName, string? Phone, string? CourseName,
    Guid? TransferMethodId, decimal Amount, string? Note);
public record InstallmentDto(Guid Id, Guid? BookingId, string TraineeName, string? Phone, string? CourseName,
    string? GroupName, string? TransferMethod, decimal Amount, string Currency, string PaidOn, string? By);

public class RecordInstallmentEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/installments", async (RecordInstallmentRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            if (req.Amount <= 0) return Results.BadRequest(new { error = "المبلغ مطلوب" });

            string? methodName = null;
            if (req.TransferMethodId is not null)
                methodName = (await db.TransferMethods.FindAsync(req.TransferMethodId))?.Name;

            var name = req.TraineeName;
            string? course = req.CourseName;
            Booking? booking = null;
            if (req.BookingId is not null)
            {
                booking = await db.Bookings
                    .Include(b => b.Course)
                    .Include(b => b.Group)
                    .FirstOrDefaultAsync(b => b.Id == req.BookingId);
                if (booking is null) return Results.NotFound(new { error = "الحجز غير موجود" });
                // a withdrawn trainee's balance is settled (incl. any refund); new money would corrupt it
                if (booking.Status == TraineeStatus.Withdrawn)
                    return Results.BadRequest(new { error = "لا يمكن تسجيل دفعة لمتدرب منسحب" });
                name = booking.Name;
                course = booking.Course?.Name;
            }

            var payment = new InstallmentPayment
            {
                BookingId = req.BookingId,
                TraineeName = name,
                Phone = req.Phone ?? booking?.Phone1,
                CourseName = course,
                TransferMethodId = req.TransferMethodId,
                TransferMethodName = methodName,
                Amount = req.Amount,
                Currency = booking?.Currency ?? Currency.Egp,
                PaidOn = DateOnly.FromDateTime(DateTime.Today),
                ByUserId = me.Id(),
                Note = req.Note,
            };
            db.InstallmentPayments.Add(payment);

            // keep the booking's balance in sync
            if (booking is not null)
            {
                booking.PaidAmount += req.Amount;
                booking.Remaining = Math.Max(0, booking.TotalPrice - booking.PaidAmount);
                if (booking.Remaining == 0) booking.PayType = PayType.Full;
            }

            await db.SaveChangesAsync();
            return Results.Created($"/api/installments/{payment.Id}",
                new InstallmentDto(payment.Id, payment.BookingId, payment.TraineeName, payment.Phone, payment.CourseName,
                    booking?.Group?.Name, payment.TransferMethodName, payment.Amount, payment.Currency.ToString(),
                    payment.PaidOn.ToString("yyyy-MM-dd"), me.FullName()));
        }).RequireAnyUser().WithTags("Installments");
}

public class DeleteInstallmentEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/installments/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var p = await db.InstallmentPayments.FindAsync(id);
            if (p is null) return Results.NotFound();
            // reverse the payment's effect on the linked booking's running balance
            if (p.BookingId is { } bid)
            {
                var booking = await db.Bookings.FindAsync(bid);
                if (booking is not null)
                {
                    booking.PaidAmount = Math.Max(0, booking.PaidAmount - p.Amount);
                    booking.Remaining = Math.Max(0, booking.TotalPrice - booking.PaidAmount);
                    booking.PayType = booking.Remaining > 0 ? PayType.Installment : PayType.Full;
                }
            }
            db.InstallmentPayments.Remove(p);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Installments");
}

public class ListInstallmentsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/installments", async (
            AcademyDbContext db,
            DateOnly? from,
            DateOnly? to,
            string? transferMethod,
            string? courseName,
            string? groupName,
            string? search) =>
        {
            var q = db.InstallmentPayments
                .Include(p => p.Booking)
                    .ThenInclude(b => b!.Group)
                .Include(p => p.Booking)
                    .ThenInclude(b => b!.Course)
                .AsQueryable();

            if (from is not null) q = q.Where(p => p.PaidOn >= from);
            if (to is not null) q = q.Where(p => p.PaidOn <= to);
            if (!string.IsNullOrWhiteSpace(transferMethod))
                q = q.Where(p => p.TransferMethodName == transferMethod);
            if (!string.IsNullOrWhiteSpace(courseName))
                q = q.Where(p => p.CourseName == courseName || (p.Booking != null && p.Booking.Course != null && p.Booking.Course.Name == courseName));
            if (!string.IsNullOrWhiteSpace(groupName))
                q = q.Where(p => p.Booking != null && p.Booking.Group != null && p.Booking.Group.Name == groupName);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                q = q.Where(p => p.TraineeName.ToLower().Contains(s)
                              || (p.Phone != null && p.Phone.Contains(s))
                              || (p.CourseName != null && p.CourseName.ToLower().Contains(s))
                              || (p.TransferMethodName != null && p.TransferMethodName.ToLower().Contains(s)));
            }

            var users = await db.Users.ToDictionaryAsync(u => u.Id, u => u.FullName);
            var list = await q.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.CreatedAt).ToListAsync();

            return Results.Ok(list.Select(p =>
            {
                var byName = p.ByUserId.HasValue && users.TryGetValue(p.ByUserId.Value, out var un) ? un : null;
                var grp = p.Booking?.Group?.Name;
                var crs = p.CourseName ?? p.Booking?.Course?.Name;
                return new InstallmentDto(
                    p.Id,
                    p.BookingId,
                    p.TraineeName,
                    p.Phone,
                    crs,
                    grp,
                    p.TransferMethodName,
                    p.Amount,
                    p.Currency.ToString(),
                    p.PaidOn.ToString("yyyy-MM-dd"),
                    byName
                );
            }));
        }).RequireManager().WithTags("Installments");
}
