using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Expenses;

public record AddExpenseRequest(string Type, string? Description, decimal Amount, Currency Currency,
    Guid? TransferMethodId, string AccountName, DateOnly Date);
public record ExpenseDto(Guid Id, string Type, string? Description, decimal Amount, string Currency,
    string AccountName, string Date, string? By);

public class AddExpenseEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/expenses", async (AddExpenseRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            if (string.IsNullOrWhiteSpace(req.Type)) return Results.BadRequest(new { error = "نوع المصروف مطلوب" });
            if (req.Amount <= 0) return Results.BadRequest(new { error = "المبلغ مطلوب" });
            if (string.IsNullOrWhiteSpace(req.AccountName)) return Results.BadRequest(new { error = "الحساب المسحوب منه مطلوب" });

            var e = new Expense
            {
                Type = req.Type,
                Description = req.Description,
                Amount = req.Amount,
                Currency = req.Currency,
                TransferMethodId = req.TransferMethodId,
                AccountName = req.AccountName,
                Date = req.Date == default ? DateOnly.FromDateTime(DateTime.Today) : req.Date,
                ByUserId = me.Id(),
            };
            db.Expenses.Add(e);
            await db.SaveChangesAsync();
            return Results.Created($"/api/expenses/{e.Id}",
                new ExpenseDto(e.Id, e.Type, e.Description, e.Amount, e.Currency.ToString(), e.AccountName,
                    e.Date.ToString("yyyy-MM-dd"), me.FullName()));
        }).RequireManager().WithTags("Expenses");
}

public class ListExpensesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/expenses", async (AcademyDbContext db, DateOnly? from, DateOnly? to) =>
        {
            var q = db.Expenses.AsQueryable();
            if (from is not null) q = q.Where(e => e.Date >= from);
            if (to is not null) q = q.Where(e => e.Date <= to);
            var list = await q.OrderByDescending(e => e.CreatedAt).ToListAsync();
            return Results.Ok(list.Select(e => new ExpenseDto(e.Id, e.Type, e.Description, e.Amount,
                e.Currency.ToString(), e.AccountName, e.Date.ToString("yyyy-MM-dd"), null)));
        }).RequireAdmin().WithTags("Expenses");
}

public class DeleteExpenseEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/expenses/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var e = await db.Expenses.FindAsync(id);
            if (e is null) return Results.NotFound();
            db.Expenses.Remove(e);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Expenses");
}
