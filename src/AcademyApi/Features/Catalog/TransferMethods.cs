using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using AcademyApi.Features.Users;
using System.Security.Claims;

namespace AcademyApi.Features.Catalog;

public record TransferMethodDto(Guid Id, string Name, string Type, string Category, decimal InitialBalance);
/// <summary>InitialBalance is honoured on create only; updates never change it.</summary>
public record CreateTransferMethodRequest(string Name, string Type, PaymentCategory Category, decimal? InitialBalance);

public class ListTransferMethodsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/transfer-methods", async (AcademyDbContext db) =>
                Results.Ok(await db.TransferMethods.OrderBy(t => t.Name)
                    .Select(t => new TransferMethodDto(t.Id, t.Name, t.Type, t.Category.ToString(), t.InitialBalance)).ToListAsync()))
            .RequireAnyUser().WithTags("Catalog");
}

public class CreateTransferMethodEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/transfer-methods", async (CreateTransferMethodRequest req, AcademyDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "اسم طريقة التحويل مطلوب" });
            if (await db.TransferMethods.AnyAsync(t => t.Name == req.Name)) return Results.Conflict(new { error = "موجودة بالفعل" });
            if (req.InitialBalance is < 0) return Results.BadRequest(new { error = "الرصيد الافتتاحي لا يمكن أن يكون بالسالب" });
            var t = new TransferMethod
            {
                Name = req.Name.Trim(),
                Type = req.Type,
                Category = req.Category,
                InitialBalance = req.InitialBalance ?? 0m,
            };
            db.TransferMethods.Add(t);
            await db.SaveChangesAsync();
            return Results.Created($"/api/transfer-methods/{t.Id}", new TransferMethodDto(t.Id, t.Name, t.Type, t.Category.ToString(), t.InitialBalance));
            // Admin-level: payment accounts are the backbone of the financial reconciliation, and the
            // only screen that manages them (لوحة الإدارة) is already admin-only — the API must agree.
        }).RequireAdmin().WithTags("Catalog");
}

public class UpdateTransferMethodEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/transfer-methods/{id:guid}", async (Guid id, CreateTransferMethodRequest req, AcademyDbContext db) =>
        {
            var t = await db.TransferMethods.FindAsync(id);
            if (t is null) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(req.Name)) t.Name = req.Name.Trim();
            if (!string.IsNullOrWhiteSpace(req.Type)) t.Type = req.Type;
            t.Category = req.Category;
            // InitialBalance is deliberately NOT updated: it is the opening balance, and rewriting
            // it would retroactively change every balance and reconciliation that has already been signed off.
            await db.SaveChangesAsync();
            return Results.Ok(new TransferMethodDto(t.Id, t.Name, t.Type, t.Category.ToString(), t.InitialBalance));
        }).RequireAdmin().WithTags("Catalog");
}

public class DeleteTransferMethodEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/transfer-methods/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var t = await db.TransferMethods.FindAsync(id);
            if (t is null) return Results.NotFound();
            db.TransferMethods.Remove(t);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Catalog");
}

public class GetTransferMethodTotalEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/transfer-methods/{id:guid}/total", async (Guid id, DateOnly? from, DateOnly? to, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            // Authorization: only admin/ceo or the manager who has this transfer method assigned
            var currentUserId = UserMapping.GetUserIdFromClaims(me);
            var currentUserRole = UserMapping.GetRoleFromClaims(me);

            if (currentUserId == null)
                return Results.Forbid();

            bool isAdminOrCeo = currentUserRole == Role.Admin || currentUserRole == Role.Ceo;

            if (!isAdminOrCeo)
            {
                // Check if the current user is a manager and has this transfer method assigned
                var user = await db.Users
                    .Include(u => u.AssignedTransferMethods)
                    .FirstOrDefaultAsync(u => u.Id == currentUserId);

                if (user == null || user.Role != Role.Manager || !user.AssignedTransferMethods.Any(tm => tm.Id == id))
                    return Results.Forbid();
            }

            // Verify the transfer method exists
            var transferMethod = await db.TransferMethods.FindAsync(id);
            if (transferMethod == null)
                return Results.NotFound();

            // Query incomes
            var incomesQuery = db.Incomes.Where(i => i.TransferMethodId == id);
            if (from != null) incomesQuery = incomesQuery.Where(i => i.Date >= from);
            if (to != null) incomesQuery = incomesQuery.Where(i => i.Date <= to);
            var incomes = await incomesQuery.ToListAsync();

            // Query expenses
            var expensesQuery = db.Expenses.Where(e => e.TransferMethodId == id);
            if (from != null) expensesQuery = expensesQuery.Where(e => e.Date >= from);
            if (to != null) expensesQuery = expensesQuery.Where(e => e.Date <= to);
            var expenses = await expensesQuery.ToListAsync();

            // Query bookings
            var bookingsQuery = db.Bookings.Where(b => b.TransferMethodId == id);
            if (from != null) bookingsQuery = bookingsQuery.Where(b => b.BusinessDate >= from);
            if (to != null) bookingsQuery = bookingsQuery.Where(b => b.BusinessDate <= to);
            var bookings = await bookingsQuery.ToListAsync();

            // Calculate net total per currency
            var totals = new Dictionary<string, decimal>();

            foreach (var income in incomes)
            {
                var currencyKey = income.Currency.ToString();
                if (!totals.ContainsKey(currencyKey))
                    totals[currencyKey] = 0;
                totals[currencyKey] += income.Amount;
            }

            foreach (var expense in expenses)
            {
                var currencyKey = expense.Currency.ToString();
                if (!totals.ContainsKey(currencyKey))
                    totals[currencyKey] = 0;
                totals[currencyKey] -= expense.Amount;
            }

            foreach (var booking in bookings)
            {
                var currencyKey = booking.Currency.ToString();
                if (!totals.ContainsKey(currencyKey))
                    totals[currencyKey] = 0;
                totals[currencyKey] += booking.PaidAmount;
            }

            // Remove zero totals? We'll keep only non-zero.
            var nonZeroTotals = totals.Where(kvp => kvp.Value != 0).ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

            return Results.Ok(nonZeroTotals);
        })
        .RequireAnyUser().WithTags("Catalog");
}