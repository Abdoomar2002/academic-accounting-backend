using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

/// <summary>
/// Enrolls an already-registered trainee into an international certificate.
/// <para>
/// <paramref name="Amount"/> is the money actually collected, not the catalog price. The catalog
/// figure is a guide: a trainee who hands over 498 or 502 for a 500 certificate is settled, not
/// short or over-paid. Whatever is collected therefore BECOMES the certificate fee, so the booking
/// never grows a phantom remainder (or a credit) out of a rounding difference.
/// </para>
/// </summary>
public record AddCertificateRequest(Guid CertificateTypeId, decimal Amount, Guid? TransferMethodId, string? Note);

/// <summary>
/// A certificate bought after registration is money received TODAY, not on the registration day.
/// It is therefore recorded as a dated payment (an installment row) rather than folded into the
/// booking's own down payment — that is what makes it land in the right day's closing and ledger
/// while still crediting the account it was actually paid into.
/// </summary>
public class AddCertificateEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/trainees/{id:guid}/certificate", async (
            Guid id, AddCertificateRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var b = await db.Bookings.Include(x => x.Course).Include(x => x.Group)
                .Include(x => x.TransferMethod).Include(x => x.CsShares)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (b is null) return Results.NotFound();

            if (b.Status == TraineeStatus.Withdrawn)
                return Results.BadRequest(new { error = "لا يمكن إضافة شهادة دولية لمتدرب منسحب" });
            if (b.CertificateTypeId is not null)
                return Results.BadRequest(new { error = $"المتدرب مشترك بالفعل في شهادة دولية ({b.CertName})" });
            if (req.Amount <= 0)
                return Results.BadRequest(new { error = "قيمة الشهادة يجب أن تكون أكبر من صفر" });

            var cert = await db.CertificateTypes.FindAsync(req.CertificateTypeId);
            if (cert is null) return Results.BadRequest(new { error = "الشهادة الدولية المختارة غير موجودة" });

            // The account is mandatory here: this is cash arriving on a specific day, and an
            // unassigned payment would leave that day's closing unreconcilable.
            if (req.TransferMethodId is null || req.TransferMethodId == Guid.Empty)
                return Results.BadRequest(new { error = "اختر الحساب الذي دخلت إليه رسوم الشهادة" });
            var method = await db.TransferMethods.FindAsync(req.TransferMethodId.Value);
            if (method is null) return Results.BadRequest(new { error = "الحساب المختار غير موجود" });

            var today = DateOnly.FromDateTime(DateTime.Today);

            b.CertificateTypeId = cert.Id;
            b.CertName = cert.Name;
            b.WantsCert = true;
            b.CertEnrolledOn = today;
            CertificateFollowUp.Start(b);
            // collected amount == the fee: nothing is left owing and nothing is over-paid
            b.CertFee = req.Amount;
            b.TotalPrice += req.Amount;
            b.PaidAmount += req.Amount;

            // Remaining/PayType are deliberately recomputed rather than assumed: the trainee may
            // still owe course installments, and that debt must be untouched by this payment.
            b.Remaining = Math.Max(0, b.TotalPrice - b.PaidAmount);
            b.PayType = b.Remaining > 0 ? PayType.Installment : PayType.Full;

            db.InstallmentPayments.Add(new InstallmentPayment
            {
                BookingId = b.Id,
                TraineeName = b.Name,
                Phone = b.Phone1,
                CourseName = b.Course?.Name,
                TransferMethodId = method.Id,
                TransferMethodName = method.Name,
                Amount = req.Amount,
                Currency = b.Currency,
                PaidOn = today,
                ByUserId = me.Id(),
                Note = string.IsNullOrWhiteSpace(req.Note)
                    ? $"رسوم شهادة دولية: {cert.Name}"
                    : $"رسوم شهادة دولية: {cert.Name} — {req.Note}",
            });

            await db.SaveChangesAsync();

            var (users, methods) = await TraineeQuery.LookupsAsync(db);
            return Results.Ok(TraineeQuery.ToDto(b, users, methods));
            // Manager / Admin / CEO only — this both changes the contract value and books money.
        }).RequireManager().WithTags("Trainees");
}
