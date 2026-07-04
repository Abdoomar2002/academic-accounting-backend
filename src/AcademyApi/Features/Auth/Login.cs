using AcademyApi.Common;
using AcademyApi.Infrastructure.Auth;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Auth;

public record LoginRequest(string Username, string Password);
public record LoginResponse(string Token, DateTime ExpiresAt, string Username, string FullName, string Role);

public class LoginEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/auth/login", Handle).AllowAnonymous().WithTags("Auth");

    private static async Task<IResult> Handle(LoginRequest req, AcademyDbContext db, JwtTokenService jwt)
    {
        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
            return Results.BadRequest(new { error = "اسم المستخدم وكلمة المرور مطلوبان" });

        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == req.Username);
        if (user is null || !PasswordHasher.Verify(req.Password, user.PasswordHash))
            return Results.Json(new { error = "اسم المستخدم أو كلمة المرور غير صحيحة" }, statusCode: 401);

        var (token, expires) = jwt.Create(user);
        return Results.Ok(new LoginResponse(token, expires, user.Username, user.FullName, user.Role.ToString()));
    }
}
