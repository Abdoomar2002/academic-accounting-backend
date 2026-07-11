using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Auth;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Users;

public record UserDto(Guid Id, string Username, string FullName, string Role, string? Phone, DateTimeOffset CreatedAt);
public record CreateUserRequest(string Username, string FullName, string Password, Role Role, string? Phone);
public record UpdateUserRequest(string? FullName, Role? Role, string? Phone, string? Password);

internal static class UserMapping
{
    public static UserDto ToDto(this AppUser u) =>
        new(u.Id, u.Username, u.FullName, u.Role.ToString(), u.Phone, u.CreatedAt);

    public static bool IsAdminLevel(Role r) => r is Role.Admin or Role.Ceo;
}

public class ListUsersEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/users", async (AcademyDbContext db) =>
                Results.Ok(await db.Users.OrderBy(u => u.FullName).Select(u => u.ToDto()).ToListAsync()))
            .RequireAdmin().WithTags("Users");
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
        app.MapGet("/api/users/assignable", async (AcademyDbContext db) =>
                Results.Ok(await db.Users.OrderBy(u => u.FullName)
                    .Select(u => new AssignableUserDto(u.Id, u.FullName, u.Role.ToString())).ToListAsync()))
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

            var user = new AppUser
            {
                Username = username,
                FullName = req.FullName.Trim(),
                Role = req.Role,
                Phone = req.Phone,
                PasswordHash = PasswordHasher.Hash(req.Password),
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return Results.Created($"/api/users/{user.Id}", user.ToDto());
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
            if (!string.IsNullOrEmpty(req.Password))
            {
                if (req.Password.Length < 4) return Results.BadRequest(new { error = "كلمة المرور 4 أحرف على الأقل" });
                user.PasswordHash = PasswordHasher.Hash(req.Password);
            }
            await db.SaveChangesAsync();
            return Results.Ok(user.ToDto());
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
            db.Users.Remove(user);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAdmin().WithTags("Users");
}
