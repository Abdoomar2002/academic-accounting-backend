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

public record ImportInstallmentRow(string? BookingId, string? TraineeName, string? Phone, string? CourseName,
    string? TransferName, decimal Amount, string? PaidOn, string? Note);
public record ImportInstallmentsRequest(List<ImportInstallmentRow> Rows);
public record ImportInstallmentIssue(int Row, string Field, string Message);
public record ImportInstallmentPreviewRow(int Row, Guid? BookingId, string TraineeName, string Phone,
    string CourseName, decimal Amount, decimal CourseBalanceBefore, decimal CourseBalanceAfter, string Status);
public record ImportInstallmentValidation(bool Valid, int RowCount, List<ImportInstallmentIssue> Issues,
    List<ImportInstallmentPreviewRow> Preview);
public record ImportInstallmentsResult(int Imported);

public static class InstallmentValidation
{
    /// <summary>Certificate price is deliberately excluded from the payable course total.</summary>
    public static decimal CourseBalance(Booking b) => Math.Max(0, b.TotalPrice - b.CertFee - b.PaidAmount);

    public static async Task<ImportInstallmentValidation> ValidateAsync(AcademyDbContext db, List<ImportInstallmentRow> rows)
    {
        var issues = new List<ImportInstallmentIssue>();
        var preview = new List<ImportInstallmentPreviewRow>();
        var bookings = await db.Bookings.Include(b => b.Course).ToListAsync();
        var methods = await db.TransferMethods.Select(m => m.Name).ToListAsync();
        var consumed = new Dictionary<Guid, decimal>();

        for (var i = 0; i < rows.Count; i++)
        {
            var n = i + 1;
            var row = rows[i];
            Booking? booking = null;
            if (Guid.TryParse(row.BookingId, out var id)) booking = bookings.FirstOrDefault(b => b.Id == id);
            if (booking is null && !string.IsNullOrWhiteSpace(row.Phone))
            {
                var matches = bookings.Where(b => (b.Phone1 == row.Phone.Trim() || b.Phone2 == row.Phone.Trim())
                    && (string.IsNullOrWhiteSpace(row.CourseName) || (b.Course?.Name ?? "").Equals(row.CourseName.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
                if (matches.Count == 1) booking = matches[0];
                else if (matches.Count > 1) issues.Add(new(n, "trainee", "يوجد أكثر من متدرب مطابق — أضف الكورس أو BookingId"));
            }
            if (booking is null && !string.IsNullOrWhiteSpace(row.TraineeName))
            {
                var matches = bookings.Where(b => b.Name.Equals(row.TraineeName.Trim(), StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(row.CourseName) || (b.Course?.Name ?? "").Equals(row.CourseName.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
                if (matches.Count == 1) booking = matches[0];
                else if (matches.Count > 1) issues.Add(new(n, "trainee", "الاسم متكرر — أضف رقم الهاتف والكورس لتحديد المتدرب"));
            }
            if (booking is null) issues.Add(new(n, "trainee", "المتدرب غير موجود في النظام"));
            if (row.Amount <= 0) issues.Add(new(n, "amount", "المبلغ يجب أن يكون أكبر من صفر"));
            if (string.IsNullOrWhiteSpace(row.TransferName) || !methods.Contains(row.TransferName.Trim(), StringComparer.OrdinalIgnoreCase))
                issues.Add(new(n, "transferName", "طريقة الدفع غير موجودة في النظام"));
            if (!string.IsNullOrWhiteSpace(row.PaidOn) && !DateOnly.TryParse(row.PaidOn, out _))
                issues.Add(new(n, "paidOn", "تاريخ الدفع غير صالح (استخدم yyyy-MM-dd)"));

            if (booking is not null)
            {
                if (booking.Status == TraineeStatus.Withdrawn) issues.Add(new(n, "trainee", "لا يمكن تسجيل دفعة لمتدرب منسحب"));
                var before = CourseBalance(booking) - consumed.GetValueOrDefault(booking.Id);
                var after = before - row.Amount;
                if (after < 0) issues.Add(new(n, "amount", $"المبلغ يتجاوز المتبقي للكورس ({before:0.##} {booking.Currency}) — رسوم الشهادة غير محتسبة"));
                consumed[booking.Id] = consumed.GetValueOrDefault(booking.Id) + Math.Max(0, row.Amount);
                preview.Add(new(n, booking.Id, booking.Name, booking.Phone1, booking.Course?.Name ?? "", row.Amount,
                    Math.Max(0, before), Math.Max(0, after), after < 0 ? "Error" : "Ready"));
            }
        }
        return new(issues.Count == 0, rows.Count, issues, preview);
    }
}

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
                var courseBalance = InstallmentValidation.CourseBalance(booking);
                if (req.Amount > courseBalance)
                    return Results.BadRequest(new { error = $"المبلغ يتجاوز المتبقي للكورس ({courseBalance:0.##} {booking.Currency}) — رسوم الشهادة غير محتسبة" });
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

public class ValidateInstallmentImportEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapPost("/api/installments/import/validate",
        async (ImportInstallmentsRequest req, AcademyDbContext db) =>
        {
            if (req.Rows is not { Count: > 0 }) return Results.BadRequest(new { error = "لا توجد صفوف للتحقق" });
            if (req.Rows.Count > 500) return Results.BadRequest(new { error = "الحد الأقصى 500 صف" });
            return Results.Ok(await InstallmentValidation.ValidateAsync(db, req.Rows));
        }).RequireManager().WithTags("Installments");
}

public class ImportInstallmentsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapPost("/api/installments/import",
        async (ImportInstallmentsRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            if (req.Rows is not { Count: > 0 }) return Results.BadRequest(new { error = "لا توجد صفوف للاستيراد" });
            if (req.Rows.Count > 500) return Results.BadRequest(new { error = "الحد الأقصى 500 صف" });
            var check = await InstallmentValidation.ValidateAsync(db, req.Rows);
            if (!check.Valid) return Results.BadRequest(new { error = "بيانات الاستيراد غير صالحة", issues = check.Issues });

            var bookings = await db.Bookings.Include(b => b.Course).ToDictionaryAsync(b => b.Id);
            var methods = await db.TransferMethods.ToListAsync();
            for (var i = 0; i < req.Rows.Count; i++)
            {
                var row = req.Rows[i];
                var match = check.Preview[i];
                var booking = bookings[match.BookingId!.Value];
                var method = methods.First(m => m.Name.Equals(row.TransferName!.Trim(), StringComparison.OrdinalIgnoreCase));
                var paidOn = string.IsNullOrWhiteSpace(row.PaidOn) ? DateOnly.FromDateTime(DateTime.Today) : DateOnly.Parse(row.PaidOn);
                db.InstallmentPayments.Add(new InstallmentPayment
                {
                    BookingId = booking.Id, TraineeName = booking.Name, Phone = booking.Phone1,
                    CourseName = booking.Course?.Name, TransferMethodId = method.Id, TransferMethodName = method.Name,
                    Amount = row.Amount, Currency = booking.Currency, PaidOn = paidOn, ByUserId = me.Id(), Note = row.Note?.Trim(),
                });
                booking.PaidAmount += row.Amount;
                booking.Remaining = Math.Max(0, booking.TotalPrice - booking.PaidAmount);
                if (booking.Remaining == 0) booking.PayType = PayType.Full;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new ImportInstallmentsResult(req.Rows.Count));
        }).RequireManager().WithTags("Installments");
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
                    if (booking.CertificatePaymentId == p.Id)
                        booking.CertificatePaymentId = null;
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
