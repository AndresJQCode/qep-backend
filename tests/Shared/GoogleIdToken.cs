using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;

namespace Qep.Testing;

/// <summary>A JWT shaped like Google's, signed with <c>Authentication:TestSigningKey</c>, so the real authentication runs without Google.
/// Linked into each test project that needs it.</summary>
internal static class GoogleIdToken
{
    private const string Issuer = "https://accounts.google.com";

    public static string Issue(byte[] signingKey, string audience, string subject, string email)
    {
        var credentials = new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: audience,
            claims: [new Claim("sub", subject), new Claim("email", email), new Claim("email_verified", "true")],
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(30),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
