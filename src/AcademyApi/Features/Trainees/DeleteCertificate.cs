using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

/// <summary>
/// Removes one trainee's certificate enrollment and reverses only the money introduced by that
/// enrollment. This is deliberately separate from the Cancelled follow-up status: cancellation is
/// operational metadata and continues to leave both the row and its accounting untouched.
/// </summary>
public class DeleteTraineeCertificateEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/trainees/{id:guid}/certificate", async (Guid id, AcademyDbContext db) =>
        {
            var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == id);
            if (booking is null) return Results.NotFound();
            if (!CertificateFollowUp.IsEnrolled(booking))
                return Results.BadRequest(new { error = "المتدرب غير مسجل في شهادة دولية" });

            var wasAddedLater = booking.CertEnrolledOn is not null;
            InstallmentPayment? certificatePayment = null;

            if (wasAddedLater)
            {
                // New enrollments retain the exact receipt id. The metadata fallback supports
                // enrollments created before that link was introduced, while the prefix prevents an
                // ordinary same-day/same-value course installment from being removed by mistake.
                if (booking.CertificatePaymentId is { } paymentId)
                {
                    certificatePayment = await db.InstallmentPayments
                        .FirstOrDefaultAsync(p => p.Id == paymentId && p.BookingId == booking.Id);
                }

                if (certificatePayment is null && booking.CertificatePaymentId is null)
                {
                    var enrolledOn = booking.CertEnrolledOn!.Value;
                    certificatePayment = await db.InstallmentPayments
                        .Where(p => p.BookingId == booking.Id
                            && p.PaidOn == enrolledOn
                            && p.Note != null
                            && p.Note.StartsWith(CertificateFollowUp.PaymentNotePrefix))
                        .OrderByDescending(p => p.CreatedAt)
                        .FirstOrDefaultAsync();
                }
            }

            var certificateFee = Math.Max(0, booking.CertFee);
            // A later enrollment added exactly the receipt amount to the contract. Prefer that
            // immutable receipt over a subsequently edited CertFee value when it still exists.
            var contractReduction = wasAddedLater && certificatePayment is not null
                ? certificatePayment.Amount
                : certificateFee;
            var previousTotal = booking.TotalPrice;
            booking.TotalPrice = Math.Max(0, booking.TotalPrice - contractReduction);

            if (wasAddedLater)
            {
                // DeleteInstallmentEndpoint already reverses PaidAmount. Therefore a missing receipt
                // means there is nothing left to subtract here (avoids a double reversal).
                if (certificatePayment is not null)
                {
                    booking.PaidAmount = Math.Max(0, booking.PaidAmount - certificatePayment.Amount);
                    db.InstallmentPayments.Remove(certificatePayment);
                }
            }
            else
            {
                // Registration-time certificates have no separate receipt. Their fee was folded into
                // the booking payment, so remove at most the amount actually collected.
                booking.PaidAmount = Math.Max(0, booking.PaidAmount - Math.Min(certificateFee, booking.PaidAmount));

                // Older registrations stored the certificate-inclusive total as OriginalPrice. Newer
                // edits may already store the course-only original price, signalled by it differing
                // from the old contract total.
                if (booking.OriginalPrice == previousTotal)
                    booking.OriginalPrice = Math.Max(0, booking.OriginalPrice - certificateFee);
            }

            booking.WantsCert = false;
            booking.CertFee = 0;
            booking.CertificateTypeId = null;
            booking.CertName = null;
            booking.CertEnrolledOn = null;
            booking.CertificatePaymentId = null;
            CertificateFollowUp.Reset(booking);

            booking.Remaining = Math.Max(0, booking.TotalPrice - booking.PaidAmount);
            booking.PayType = booking.Remaining > 0 ? PayType.Installment : PayType.Full;
            if (booking.PayType == PayType.Full)
                booking.InstallmentDueDate = null;

            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireManager().WithTags("Trainees");
}
