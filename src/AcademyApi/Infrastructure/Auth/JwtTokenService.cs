using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AcademyApi.Domain;
using Microsoft.IdentityModel.Tokens;

namespace AcademyApi.Infrastructure.Auth;

public class JwtOptions
{
    public string Key { get; set; } = "";
    public string Issuer { get; set; } = "AcademyApi";
    public string Audience { get; set; } = "AcademyApp";
    public int ExpiryHours { get; set; } = 12;
}

public class JwtTokenService(JwtOptions options)
{
    public (string token, DateTime expires) Create(AppUser user)
    {
        var expires = DateTime.UtcNow.AddHours(options.ExpiryHours);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim("fullName", user.FullName),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
        };
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Key));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(options.Issuer, options.Audience, claims, expires: expires, signingCredentials: creds);
        return (new JwtSecurityTokenHandler().WriteToken(jwt), expires);
    }
}
