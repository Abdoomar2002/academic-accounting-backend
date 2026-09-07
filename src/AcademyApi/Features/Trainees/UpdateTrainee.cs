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
    Guid? CertificateTypeId,
    decimal? PaidAmount,
    string? InstallmentDueDate,
    string? MarketerName,
    string? CsName,
    string? Notes,
    string? RowColor,
    Guid? AddedByUserId,
    List<CsShareInput>? CsShares,
    RegistrationType? RegistrationType,
    bool? IsRecordedTraining,
    LeadSource? LeadSource,
    string? TraineeSource);

public class UpdateTraineeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/trainees/{id:guid}", async (Guid id, UpdateTraineeRequest req, AcademyDbContext db) =>
        {
            var b = await db.Bookings.Include(x => x.CsShares).FirstOrDefaultAsync(x => x.Id == id);
            if (b is null) return Results.NotFound();
            var hadCertificate = CertificateFollowUp.IsEnrolled(b);

            // Replace the CS assignment when sent (total 100% through assignee-count × 100%); null/empty = untouched.
            // Merged in place (update / remove / add) rather than delete-all + reinsert, so the same
            // user keeps their row and the (BookingId, UserId) unique index never churns.
            if (req.CsShares is { Count: > 0 })
            {
                var (shares, shareError) = await CsShareLogic.BuildAsync(db, req.CsShares, null);
                if (shareError is not null) return Results.BadRequest(new { error = shareError });

                var stale = b.CsShares.Where(e => shares!.All(s => s.UserId != e.UserId)).ToList();
                foreach (var e in stale) b.CsShares.Remove(e);
                foreach (var s in shares!)
                {
                    var current = b.CsShares.FirstOrDefault(e => e.UserId == s.UserId);
                    if (current is not null)
                    {
                        current.Percent = s.Percent;
                    }
                    else
                    {
                        // db.Add (not a plain collection add): Guid PKs are "generated on add", so an
                        // entity with a pre-set id discovered only via the navigation would be inferred
                        // as Modified and produce a phantom UPDATE. EF's fixup links it to b.CsShares.
                        db.BookingCsShares.Add(new BookingCsShare { BookingId = b.Id, UserId = s.UserId, Percent = s.Percent });
                    }
                }
                var names = await db.Users.ToDictionaryAsync(u => u.Id, u => u.FullName);
                b.CsName = CsShareLogic.DisplayName(shares!, names);
            }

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
            if (req.WantsCert is { } wc)
            {
                b.WantsCert = wc;
                if (!wc)
                {
                    // certificate removed — clear the choice so it doesn't linger on the record
                    b.CertificateTypeId = null;
                    b.CertName = null;
                    CertificateFollowUp.Reset(b);
                }
                else if (!hadCertificate)
                    CertificateFollowUp.Start(b);
            }
            if (req.CertFee is { } cf) b.CertFee = cf;
            if (req.CertificateTypeId is not null)
            {
                if (req.CertificateTypeId == Guid.Empty)
                {
                    b.CertificateTypeId = null;
                    b.CertName = null;
                    b.WantsCert = false;
                    CertificateFollowUp.Reset(b);
                }
                else
                {
                    var cert = await db.CertificateTypes.FindAsync(req.CertificateTypeId);
                    if (cert is null) return Results.BadRequest(new { error = "الشهادة الدولية المختارة غير موجودة" });
                    var certificateChanged = b.CertificateTypeId != cert.Id || !CertificateFollowUp.IsEnrolled(b);
                    b.CertificateTypeId = cert.Id;
                    b.CertName = cert.Name;
                    b.WantsCert = true;
                    if (certificateChanged)
                        CertificateFollowUp.Start(b);
                }
            }
            if (req.MarketerName is not null && !string.IsNullOrWhiteSpace(req.MarketerName)) b.MarketerName = req.MarketerName.Trim();
            // CsName is derived from the CS split when one exists — never overwrite it with free text
            if (req.CsName is not null && req.CsShares is not { Count: > 0 } && b.CsShares.Count == 0)
                b.CsName = req.CsName;
            if (req.Notes is not null) b.Notes = req.Notes;
            if (req.RowColor is not null) b.RowColor = string.IsNullOrWhiteSpace(req.RowColor) ? null : req.RowColor;
            if (req.AddedByUserId is not null) b.AddedByUserId = req.AddedByUserId == Guid.Empty ? null : req.AddedByUserId;
            if (req.InstallmentDueDate is not null) b.InstallmentDueDate = req.InstallmentDueDate;
            if (req.RegistrationType is { } rt) b.RegistrationType = rt;
            if (req.IsRecordedTraining is { } isRecordedTraining) b.IsRecordedTraining = isRecordedTraining;
            if (req.LeadSource is { } ls) b.LeadSource = ls;
            if (req.TraineeSource is not null) b.TraineeSource = string.IsNullOrWhiteSpace(req.TraineeSource) ? null : req.TraineeSource.Trim();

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
