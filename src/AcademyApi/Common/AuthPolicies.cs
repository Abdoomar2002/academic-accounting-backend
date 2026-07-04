using System.Security.Claims;
using AcademyApi.Domain;

namespace AcademyApi.Common;

/// <summary>Role-gating helpers used by the slices to express access intent inline.</summary>
public static class AuthPolicies
{
    public static RouteHandlerBuilder RequireAdmin(this RouteHandlerBuilder b) =>
        b.RequireAuthorization(p => p.RequireRole(nameof(Role.Admin), nameof(Role.Ceo)));

    public static RouteHandlerBuilder RequireManager(this RouteHandlerBuilder b) =>
        b.RequireAuthorization(p => p.RequireRole(nameof(Role.Manager), nameof(Role.Admin), nameof(Role.Ceo)));

    public static RouteHandlerBuilder RequireMarketing(this RouteHandlerBuilder b) =>
        b.RequireAuthorization(p => p.RequireRole(nameof(Role.Marketing), nameof(Role.Admin), nameof(Role.Ceo)));

    public static RouteHandlerBuilder RequireAnyUser(this RouteHandlerBuilder b) =>
        b.RequireAuthorization();
}

public static class CurrentUser
{
    public static Guid? Id(this ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    public static string FullName(this ClaimsPrincipal user) =>
        user.FindFirstValue("fullName") ?? user.Identity?.Name ?? "";
}
