using System.Security.Claims;
using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;

namespace Bootstrapper.UnitTests;

/// <summary>Spec 989: the session a push device is bound to is the one of the session cookie, never a claim of another scheme.</summary>
public sealed class HttpPushRegistrationSessionTests
{
    private static readonly Guid Session = Guid.Parse("01900000-0000-7000-8000-0000000000d1");

    [Fact]
    public void ReadsTheSessionOfTheCookie() =>
        Assert.Equal(Session, SessionOf(SessionCookieAuthenticationHandler.AuthenticationSchemeName, withClaim: true));

    [Fact]
    public void IsNullWithoutASessionClaim() =>
        Assert.Null(SessionOf(DevelopmentAuthenticationHandler.AuthenticationSchemeName, withClaim: false));

    [Fact]
    public void IgnoresAnotherScheme() => Assert.Null(SessionOf(ApiKeyDefaults.AuthenticationScheme, withClaim: true));

    [Fact]
    public void IsNullOutsideARequest() => Assert.Null(new HttpPushRegistrationSession(new HttpContextAccessor()).SessionId);

    private static Guid? SessionOf(string scheme, bool withClaim)
    {
        Claim[] claims = withClaim ? [new Claim("qep_sid", Session.ToString())] : [];
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, scheme)) };
        return new HttpPushRegistrationSession(new HttpContextAccessor { HttpContext = context }).SessionId;
    }
}
