using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Catalog;

public record CertificateTypeDto(Guid Id, string Name, decimal FeeEgp, decimal FeeUsd);
public record UpsertCertificateTypeRequest(string Name, decimal FeeEgp, decimal FeeUsd);

/// <summary>
/// Catalog of international certificates the academy offers. The admin customizes the list
/// (name + default fee per currency); registration then offers a choice from it instead of the
/// old single hard-coded certificate.
/// </summary>
public class ListCertificateTypesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/certificate-types", async (AcademyDbContext db) =>
                Results.Ok(await db.CertificateTypes.OrderBy(c => c.Name)
                    .Select(c => new CertificateTypeDto(c.Id, c.Name, c.FeeEgp, c.FeeUsd)).ToListAsync()))
            .RequireAnyUser().WithTags("Catalog");
}

public class CreateCertificateTypeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/certificate-types", async (UpsertCertificateTypeRequest req, AcademyDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "اسم الشهادة مطلوب" });
            if (req.FeeEgp < 0 || req.FeeUsd < 0) return Results.BadRequest(new { error = "رسوم الشهادة لا يمكن أن تكون بالسالب" });
            if (await db.CertificateTypes.AnyAsync(c => c.Name == req.Name.Trim()))
                return Results.Conflict(new { error = "الشهادة موجودة بالفعل" });
            var c = new CertificateType { Name = req.Name.Trim(), FeeEgp = req.FeeEgp, FeeUsd = req.FeeUsd };
            db.CertificateTypes.Add(c);
            await db.SaveChangesAsync();
            return Results.Created($"/api/certificate-types/{c.Id}", new CertificateTypeDto(c.Id, c.Name, c.FeeEgp, c.FeeUsd));
        }).RequireAdmin().WithTags("Catalog");
}

public class UpdateCertificateTypeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/certificate-types/{id:guid}", async (Guid id, UpsertCertificateTypeRequest req, AcademyDbContext db) =>
        {
            var c = await db.CertificateTypes.FindAsync(id);
            if (c is null) return Results.NotFound();
            if (req.FeeEgp < 0 || req.FeeUsd < 0) return Results.BadRequest(new { error = "رسوم الشهادة لا يمكن أن تكون بالسالب" });
            if (!string.IsNullOrWhiteSpace(req.Name)) c.Name = req.Name.Trim();
            c.FeeEgp = req.FeeEgp;
            c.FeeUsd = req.FeeUsd;
            await db.SaveChangesAsync();
            return Results.Ok(new CertificateTypeDto(c.Id, c.Name, c.FeeEgp, c.FeeUsd));
        }).RequireAdmin().WithTags("Catalog");
}

public class DeleteCertificateTypeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/certificate-types/{id:guid}", async (Guid id, AcademyDbContext db) =>
        {
            var c = await db.CertificateTypes.FindAsync(id);
            if (c is null) return Results.NotFound();
            // detach bookings explicitly (not via DB cascade) — they keep their CertName snapshot
            var linked = await db.Bookings.Where(b => b.CertificateTypeId == id).ToListAsync();
            foreach (var b in linked) b.CertificateTypeId = null;
            db.CertificateTypes.Remove(c);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Catalog");
}
