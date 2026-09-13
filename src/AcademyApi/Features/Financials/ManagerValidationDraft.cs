using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Features.Users;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Financials;

public record SetManagerValidationDraftRequest(DateOnly? FromDate, DateOnly? ToDate,
    Guid TransferMethodId, decimal? Amount);

/// <summary>Persists an unfinished amount without changing the approved actual balance.</summary>
public class SetManagerValidationDraftEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/financials/manager-validation/draft", Handle)
            .RequireAnyUser().WithTags("Financials");

    private static async Task<IResult> Handle(SetManagerValidationDraftRequest req,
        AcademyDbContext db, ClaimsPrincipal user)
    {
        if (req.FromDate == DateOnly.MinValue || req.ToDate == DateOnly.MinValue ||
            req.TransferMethodId == Guid.Empty)
            return Results.BadRequest(new { error = "Valid dates and transfer method are required." });

        // Match the GET endpoint's default and reversed-bound normalization exactly.
        var dayFrom = req.FromDate ?? DateOnly.FromDateTime(DateTime.Today);
        var dayTo = req.ToDate ?? DateOnly.FromDateTime(DateTime.Today);
        var fromDate = dayFrom <= dayTo ? dayFrom : dayTo;
        var toDate = dayFrom <= dayTo ? dayTo : dayFrom;

        var currentUserId = UserMapping.GetUserIdFromClaims(user);
        if (currentUserId is null) return Results.Unauthorized();

        var currentUser = await db.Users.Include(u => u.AssignedTransferMethods)
            .FirstOrDefaultAsync(u => u.Id == currentUserId);
        if (currentUser is null) return Results.NotFound();
        if (currentUser.Role != Role.Manager ||
            currentUser.AssignedTransferMethods.All(t => t.Id != req.TransferMethodId))
            return Results.Forbid();

        var existing = await db.ManagerValidationDrafts.FirstOrDefaultAsync(d =>
            d.FromDate == fromDate && d.ToDate == toDate && d.TransferMethodId == req.TransferMethodId);
        if (req.Amount is null)
        {
            if (existing is not null) db.ManagerValidationDrafts.Remove(existing);
        }
        else if (existing is null)
        {
            db.ManagerValidationDrafts.Add(new ManagerValidationDraft
            {
                FromDate = fromDate,
                ToDate = toDate,
                TransferMethodId = req.TransferMethodId,
                Amount = req.Amount.Value
            });
        }
        else
        {
            existing.Amount = req.Amount.Value;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync();
        return Results.Ok(new { fromDate, toDate, req.TransferMethodId, req.Amount });
    }
}
