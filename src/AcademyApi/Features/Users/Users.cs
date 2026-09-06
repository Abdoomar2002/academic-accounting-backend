using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Auth;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Users;

public record UserDto(Guid Id, string Username, string FullName, string Role, string? Phone, DateTimeOffset CreatedAt,
    Guid? TeamLeaderId, string? TeamLeaderName, decimal MonthlySalary);
public record CreateUserRequest(string Username, string FullName, string Password, Role Role, string? Phone,
    Guid? TeamLeaderId, decimal? MonthlySalary);
public record UpdateUserRequest(string? FullName, Role? Role, string? Phone, string? Password,
    Guid? TeamLeaderId, decimal? MonthlySalary);

internal static class UserMapping
{
    public static UserDto ToDto(this AppUser u, string? teamLeaderName = null) =>
        new(u.Id, u.Username, u.FullName, u.Role.ToString(), u.Phone, u.CreatedAt, u.TeamLeaderId, teamLeaderName,
            u.MonthlySalary);

    public static bool IsAdminLevel(Role r) => r is Role.Admin or Role.Ceo;

    /// <summary>Display name of a user's team leader, so responses carry it like the list does.</summary>
    public static async Task<string?> LeaderNameAsync(AcademyDbContext db, Guid? leaderId) =>
        leaderId is null ? null : (await db.Users.FirstOrDefaultAsync(u => u.Id == leaderId))?.FullName;

    /// <summary>
    /// Validates a requested team-leader assignment. Guid.Empty clears it. The target must exist
    /// and actually be a TeamLeader, and nobody may lead themselves.
    /// </summary>
    public static async Task<(bool Ok, string? Error, Guid? Value)> ResolveTeamLeaderAsync(
        AcademyDbContext db, Guid? requested, Guid? selfId)
    {
        if (requested is null) return (true, null, null); // not provided → leave as-is
        if (requested == Guid.Empty) return (true, null, null);
        if (requested == selfId) return (false, "لا يمكن أن يكون المستخدم قائداً لنفسه", null);
        var leader = await db.Users.FirstOrDefaultAsync(u => u.Id == requested);
        if (leader is null) return (false, "قائد الفريق المختار غير موجود", null);
        if (leader.Role != Role.TeamLeader)
            return (false, "المستخدم المختار ليس قائد فريق", null);
        return (true, null, requested);
    }

    public static Role GetRoleFromClaims(ClaimsPrincipal user)
    {
        var roleClaim = user.FindFirst(c => c.Type == "role") ?? user.FindFirst(c => c.Type == "http://schemas.microsoft.com/ws/2008/06/identity/claims/role");
        if (roleClaim != null && Enum.TryParse<Role>(roleClaim.Value, true, out var role))
            return role;
        return Role.Cs; // default fallback
    }

    public static Guid? GetUserIdFromClaims(ClaimsPrincipal user)
    {
        var userIdClaim = user.FindFirst(c => c.Type == "sub") ?? user.FindFirst(c => c.Type == "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier");
        if (userIdClaim != null && Guid.TryParse(userIdClaim.Value, out var userId))
            return userId;
        return null;
    }
}

public class ListUsersEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/users", async (AcademyDbContext db) =>
        {
            var users = await db.Users.OrderBy(u => u.FullName).ToListAsync();
            var names = users.ToDictionary(u => u.Id, u => u.FullName);
            return Results.Ok(users.Select(u =>
                u.ToDto(u.TeamLeaderId is { } tid && names.TryGetValue(tid, out var n) ? n : null)));
        }).RequireAdmin().WithTags("Users");
}

public record AssignableUserDto(Guid Id, string FullName, string Role);

/// <summary>
/// Minimal user directory (id + name + role only) available to every signed-in user, so the
/// registration form can offer colleagues for the CS percentage split. The full user list
/// (with phones/usernames) stays admin-only above.
/// </summary>
public class ListAssignableUsersEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/users/assignable", async (AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var q = db.Users.AsQueryable();
            var teamUserIds = await TeamLeaderScope.UserIdsAsync(db, me);
            if (teamUserIds is not null) q = q.Where(u => teamUserIds.Contains(u.Id));

            return Results.Ok(await q.OrderBy(u => u.FullName)
                .Select(u => new AssignableUserDto(u.Id, u.FullName, u.Role.ToString())).ToListAsync());
        })
            .RequireAnyUser().WithTags("Users");
}

public class CreateUserEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/users", async (CreateUserRequest req, AcademyDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Username)) return Results.BadRequest(new { error = "اسم المستخدم مطلوب" });
            if (string.IsNullOrWhiteSpace(req.FullName)) return Results.BadRequest(new { error = "الاسم الكامل مطلوب" });
            if (string.IsNullOrEmpty(req.Password) || req.Password.Length < 4)
                return Results.BadRequest(new { error = "كلمة المرور 4 أحرف على الأقل" });
            var username = req.Username.Trim().ToLowerInvariant();
            if (await db.Users.AnyAsync(u => u.Username == username))
                return Results.Conflict(new { error = "اسم المستخدم مستخدم بالفعل" });

            var (okLeader, leaderError, leaderId) = await UserMapping.ResolveTeamLeaderAsync(db, req.TeamLeaderId, null);
            if (!okLeader) return Results.BadRequest(new { error = leaderError });

            var user = new AppUser
            {
                Username = username,
                FullName = req.FullName.Trim(),
                Role = req.Role,
                Phone = req.Phone,
                TeamLeaderId = leaderId,
                MonthlySalary = req.MonthlySalary ?? 0m,
                PasswordHash = PasswordHasher.Hash(req.Password),
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return Results.Created($"/api/users/{user.Id}",
                user.ToDto(await UserMapping.LeaderNameAsync(db, user.TeamLeaderId)));
        }).RequireAdmin().WithTags("Users");
}

public class UpdateUserEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/users/{id:guid}", async (Guid id, UpdateUserRequest req, AcademyDbContext db) =>
        {
            var user = await db.Users.FindAsync(id);
            if (user is null) return Results.NotFound();

            // Don't allow demoting the last admin-level account.
            if (req.Role is { } newRole && UserMapping.IsAdminLevel(user.Role) && !UserMapping.IsAdminLevel(newRole))
            {
                var admins = await db.Users.CountAsync(u => u.Role == Role.Admin || u.Role == Role.Ceo);
                if (admins <= 1) return Results.BadRequest(new { error = "لا يمكن إزالة آخر مدير من النظام" });
            }

            if (!string.IsNullOrWhiteSpace(req.FullName)) user.FullName = req.FullName.Trim();
            if (req.Role is { } r) user.Role = r;
            if (req.Phone is not null) user.Phone = req.Phone;
            if (req.MonthlySalary is { } salary) user.MonthlySalary = salary;
            if (req.TeamLeaderId is not null)
            {
                if (req.TeamLeaderId == Guid.Empty)
                {
                    user.TeamLeaderId = null; // removed from the team
                }
                else
                {
                    var (ok, err, value) = await UserMapping.ResolveTeamLeaderAsync(db, req.TeamLeaderId, user.Id);
                    if (!ok) return Results.BadRequest(new { error = err });
                    user.TeamLeaderId = value;
                }
            }
            if (!string.IsNullOrEmpty(req.Password))
            {
                if (req.Password.Length < 4) return Results.BadRequest(new { error = "كلمة المرور 4 أحرف على الأقل" });
                user.PasswordHash = PasswordHasher.Hash(req.Password);
            }
            await db.SaveChangesAsync();
            return Results.Ok(user.ToDto(await UserMapping.LeaderNameAsync(db, user.TeamLeaderId)));
        }).RequireAdmin().WithTags("Users");
}

public class DeleteUserEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/users/{id:guid}", async (Guid id, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            var user = await db.Users.FindAsync(id);
            if (user is null) return Results.NotFound();
            if (me.Id() == id) return Results.BadRequest(new { error = "لا يمكنك حذف حسابك الحالي" });
            if (UserMapping.IsAdminLevel(user.Role))
            {
                var admins = await db.Users.CountAsync(u => u.Role == Role.Admin || u.Role == Role.Ceo);
                if (admins <= 1) return Results.BadRequest(new { error = "لا يمكن حذف آخر مدير من النظام" });
            }
            // release this leader's team first — the FK is NoAction, and members must survive
            var team = await db.Users.Where(u => u.TeamLeaderId == id).ToListAsync();
            foreach (var member in team) member.TeamLeaderId = null;

            db.Users.Remove(user);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Users");

    // Transfer method assignment endpoints
    public class GetUserTransferMethodsEndpoint : IEndpoint
    {
        public void Map(IEndpointRouteBuilder app) =>
            app.MapGet("/api/users/{id:guid}/transfer-methods", async (Guid id, AcademyDbContext db, ClaimsPrincipal me) =>
            {
                // Users can see their own transfer methods, admins can see anyone's
                var currentUserId = UserMapping.GetUserIdFromClaims(me);
                if (currentUserId == null || (currentUserId != id && !UserMapping.IsAdminLevel(UserMapping.GetRoleFromClaims(me))))
                    return Results.Forbid();

                var user = await db.Users.Include(u => u.AssignedTransferMethods)
                    .FirstOrDefaultAsync(u => u.Id == id);
                if (user is null) return Results.NotFound();

                return Results.Ok(user.AssignedTransferMethods
                    .Select(t => new { t.Id, t.Name, t.Type, t.InitialBalance })
                    .ToList());
            })
            .RequireAnyUser().WithTags("Users");
    }

    public class AssignUserTransferMethodsEndpoint : IEndpoint
    {
        public void Map(IEndpointRouteBuilder app) =>
            app.MapPut("/api/users/{id:guid}/transfer-methods", async (Guid id, List<Guid> transferMethodIds, AcademyDbContext db, ClaimsPrincipal me) =>
            {
                // Only admins can assign transfer methods to users
                if (!UserMapping.IsAdminLevel(UserMapping.GetRoleFromClaims(me)))
                    return Results.Forbid();

                var user = await db.Users.Include(u => u.AssignedTransferMethods)
                    .FirstOrDefaultAsync(u => u.Id == id);
                if (user is null) return Results.NotFound();

                // Validate that all transfer method IDs exist
                var transferMethods = await db.TransferMethods
                    .Where(tm => transferMethodIds.Contains(tm.Id))
                    .ToListAsync();

                if (transferMethods.Count != transferMethodIds.Count)
                    return Results.BadRequest(new { error = "بعض طرق التحويل غير موجودة" });

                // Clear current assignments and add new ones
                user.AssignedTransferMethods.Clear();
                user.AssignedTransferMethods.AddRange(transferMethods);

                await db.SaveChangesAsync();
                return Results.Ok(new { message = "تم تعيين طرق التحويل بنجاح" });
            })
            .RequireAdmin().WithTags("Users");
    }
}
