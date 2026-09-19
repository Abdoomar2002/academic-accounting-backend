using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Trainees;

internal static class CertificateFollowUp
{
    public const string PaymentNotePrefix = "رسوم شهادة دولية:";

    public static bool IsEnrolled(Booking booking) =>
        booking.WantsCert || booking.CertificateTypeId is not null || booking.CertName is not null;

    /// <summary>Starts a fresh follow-up whenever a certificate is first selected or replaced.</summary>
    public static void Start(Booking booking)
    {
        booking.CertificateStatus = CertificateStatus.Pending;
        booking.CertificateStatusNote = null;
        booking.CertificateStatusUpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Clears stale follow-up details when the certificate request is removed.</summary>
    public static void Reset(Booking booking)
    {
        booking.CertificateStatus = CertificateStatus.Pending;
        booking.CertificateStatusNote = null;
        booking.CertificateStatusUpdatedAt = null;
    }

    public static string PaymentNote(string certificateName, string? note) =>
        string.IsNullOrWhiteSpace(note)
            ? $"{PaymentNotePrefix} {certificateName}"
            : $"{PaymentNotePrefix} {certificateName} — {note}";
}

public record UpdateCertificateStatusRequest(string? Status, string? Note);

/// <summary>
/// Lists every certificate request visible to the current user. Unlike the general trainee list,
/// certificate follow-up intentionally includes postponed, withdrawn and commission-settled rows.
/// </summary>
public class ListCertificateTraineesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/trainees/certificates", async (AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var query = db.Bookings
                .Include(b => b.Course)
                .Include(b => b.Group)
                .Include(b => b.TransferMethod)
                .Include(b => b.CsShares)
                .AsQueryable();

            query = TeamLeaderScope.RestrictBookings(
                query,
                await TeamLeaderScope.BookingUserIdsAsync(db, me));

            query = query.Where(b => b.WantsCert || b.CertificateTypeId != null || b.CertName != null);

            var bookings = await query
                .OrderByDescending(b => b.CertificateStatusUpdatedAt ?? b.CreatedAt)
                .ToListAsync();
            var (users, methods) = await TraineeQuery.LookupsAsync(db);
            return Results.Ok(bookings.Select(b => TraineeQuery.ToDto(b, users, methods)));
        }).RequireAnyUser().WithTags("Trainees");
}

/// <summary>Updates only certificate follow-up metadata; it never changes money or trainee state.</summary>
public class UpdateCertificateStatusEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/trainees/{id:guid}/certificate-status", async (
            Guid id, UpdateCertificateStatusRequest request, AcademyDbContext db) =>
        {
            var statusName = Enum.GetNames<CertificateStatus>()
                .FirstOrDefault(name => name.Equals(request.Status?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (statusName is null)
                return Results.BadRequest(new { error = "حالة الشهادة غير صالحة" });
            var status = Enum.Parse<CertificateStatus>(statusName);

            var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            if (note?.Length > 1000)
                return Results.BadRequest(new { error = "ملاحظة متابعة الشهادة يجب ألا تتجاوز 1000 حرف" });

            var booking = await db.Bookings
                .Include(b => b.Course)
                .Include(b => b.Group)
                .Include(b => b.TransferMethod)
                .Include(b => b.CsShares)
                .FirstOrDefaultAsync(b => b.Id == id);
            if (booking is null) return Results.NotFound();
            if (!CertificateFollowUp.IsEnrolled(booking))
                return Results.BadRequest(new { error = "المتدرب غير مسجل في شهادة دولية" });

            booking.CertificateStatus = status;
            booking.CertificateStatusNote = note;
            booking.CertificateStatusUpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();

            var (users, methods) = await TraineeQuery.LookupsAsync(db);
            return Results.Ok(TraineeQuery.ToDto(booking, users, methods));
        }).RequireManager().WithTags("Trainees");
}
