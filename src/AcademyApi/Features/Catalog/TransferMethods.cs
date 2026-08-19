using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
            // it would retroactively change every balance and reconciliation computed since.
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
