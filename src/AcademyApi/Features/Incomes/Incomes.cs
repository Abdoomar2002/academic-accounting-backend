using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace AcademyApi.Features.Incomes
{
    public record AddIncomeRequest(string Type, string? Description, decimal Amount, Currency Currency,
     Guid? TransferMethodId, string AccountName, DateOnly Date);
    public record IncomeDto(Guid Id, string Type, string? Description, decimal Amount, string Currency,
        string AccountName, string Date, string? By);

    public class AddIncomeEndpoint : IEndpoint
    {
        public void Map(IEndpointRouteBuilder app) =>
            app.MapPost("/api/incomes", async (AddIncomeRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
            {
                if (string.IsNullOrWhiteSpace(req.Type)) return Results.BadRequest(new { error = "نوع الدخل مطلوب" });
                if (req.Amount <= 0) return Results.BadRequest(new { error = "المبلغ مطلوب" });
                if (req.TransferMethodId is null) return Results.BadRequest(new { error = "طريقة التحويل مطلوبة" });
                var method = await db.TransferMethods.FindAsync(req.TransferMethodId.Value);
                if (method is null) return Results.BadRequest(new { error = "طريقة التحويل غير موجودة" });

                var i = new Income
                {
                    Type = req.Type,
                    Description = req.Description,
                    Amount = req.Amount,
                    Currency = req.Currency,
                    TransferMethodId = req.TransferMethodId,
                    // Never trust the free-text account name; managers may select only a catalogued transfer method.
                    AccountName = method.Name,
                    Date = req.Date == default ? DateOnly.FromDateTime(DateTime.Today) : req.Date,
                    ByUserId = me.Id(),
                };
                db.Incomes.Add(i);
                await db.SaveChangesAsync();
                return Results.Created($"/api/incomes/{i.Id}",
                    new IncomeDto(i.Id, i.Type, i.Description, i.Amount, i.Currency.ToString(), i.AccountName,
                        i.Date.ToString("yyyy-MM-dd"), me.FullName()));
            }).RequireManager().WithTags("Incomes");
    }

    public class ListIncomesEndpoint : IEndpoint
    {
        public void Map(IEndpointRouteBuilder app) =>
            app.MapGet("/api/incomes", async (AcademyDbContext db, DateOnly? from, DateOnly? to) =>
            {
                var q = db.Incomes.AsQueryable();
                if (from is not null) q = q.Where(e => e.Date >= from);
                if (to is not null) q = q.Where(e => e.Date <= to);
                var list = await q.OrderByDescending(e => e.CreatedAt).ToListAsync();
                return Results.Ok(list.Select(e => new IncomeDto(e.Id, e.Type, e.Description, e.Amount,
                    e.Currency.ToString(), e.AccountName, e.Date.ToString("yyyy-MM-dd"), null)));
            }).RequireManager().WithTags("Incomes");
    }

    public class DeleteIncomeEndpoint : IEndpoint
    {
        public void Map(IEndpointRouteBuilder app) =>
            app.MapDelete("/api/incomes/{id:guid}", async (Guid id, AcademyDbContext db) =>
            {
                var i = await db.Incomes.FindAsync(id);
                if (i is null) return Results.NotFound();
                db.Incomes.Remove(i);
                await db.SaveChangesAsync();
                return Results.NoContent();
            }).RequireAdmin().WithTags("Incomes");
    }

}
