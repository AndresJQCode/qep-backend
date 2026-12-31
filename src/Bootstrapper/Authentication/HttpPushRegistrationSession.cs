using Microsoft.AspNetCore.Http;
using Modules.Notifications.Application;

namespace Bootstrapper.Authentication;

/// <summary>
/// Spec 989: the session of the request that registers a push device, read from the claim <see cref="SessionCookieAuthenticationHandler"/>
/// adds. Only the identity of the cookie scheme counts: the development stub and an API key have no session, so the answer is <c>null</c>.
/// </summary>
internal sealed class HttpPushRegistrationSession(IHttpContextAccessor accessor) : IPushRegistrationSession
{
    public Guid? SessionId
    {
        get
        {
            var identity = accessor.HttpContext?.User.Identities.FirstOrDefault(candidate =>
                candidate.IsAuthenticated
                && candidate.AuthenticationType == SessionCookieAuthenticationHandler.AuthenticationSchemeName);
            return Guid.TryParse(identity?.FindFirst(QepClaimTypes.SessionId)?.Value, out var sessionId) ? sessionId : null;
        }
    }
}
