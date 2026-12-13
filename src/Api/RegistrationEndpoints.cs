using System.Security.Claims;
using Bootstrapper.Authentication;
using Microsoft.Extensions.Options;
using Modules.Identity.Application;
using Modules.Identity.Infrastructure;
using Modules.Tenancy.Application;

namespace Api;

/// <summary>
/// Auto-registro público de tenants (ADR 0017). La disponibilidad la gobierna el flag
/// <c>Registration:PublicTenantSignupEnabled</c> (false por defecto); el backend es la
/// única fuente de verdad y siempre lo hace cumplir. Registrar un tenant es la única
/// excepción al aprovisionamiento sólo-por-invitación y está acotado al owner del tenant
/// nuevo.
/// </summary>
public static class RegistrationEndpoints
{
    private const string Provider = "google";
    private const string FlagKey = "Registration:PublicTenantSignupEnabled";

    public static IEndpointRouteBuilder MapRegistrationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/auth/registration-policy", GetPolicy)
            .AllowAnonymous()
            .WithTags("Authentication")
            .Produces<RegistrationPolicyResponse>();

        // El registro pasa antes de que exista cualquier sesión, directo del bearer token
        // de Google (mismo razonamiento que /auth/session — ver AuthSessionEndpoints
        // y QepAuthenticationRegistration.AddQepAuthentication).
        var registerTenant = endpoints.MapPost("/api/v1/auth/register-tenant", RegisterAsync);
        registerTenant.RequireGoogleBearerOrDevStub(endpoints.ServiceProvider);
        registerTenant
            .WithTags("Authentication")
            .Produces<RegisterTenantResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static IResult GetPolicy(IConfiguration configuration) =>
        Results.Ok(new RegistrationPolicyResponse(IsEnabled(configuration)));

    private static async Task<IResult> RegisterAsync(
        HttpContext httpContext,
        RegisterTenantRequest request,
        IConfiguration configuration,
        IOwnerProvisioning ownerProvisioning,
        ITenantRegistration tenantRegistration,
        ISessionService sessionService,
        IOptions<QepSessionOptions> sessionOptions,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled(configuration))
        {
            return SignupDisabledProblem();
        }

        var user = httpContext.User;
        var subject = user.FindFirstValue("sub")
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(subject))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "The token is missing a subject claim.");
        }

        var email = user.FindFirstValue("email");
        var emailVerified = string.Equals(
            user.FindFirstValue("email_verified"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        var data = ToRegistrationData(
            request.DisplayName,
            request.Slug,
            request.DefaultCulture,
            request.TimeZone,
            request.DateFormat,
            request.Language,
            ownerName: request.OwnerName);

        // Antes de aprovisionar: no hay compensación, así que un cuerpo inválido no puede dejar un usuario sin membresía.
        await tenantRegistration.EnsureRegistrableAsync(data, cancellationToken);

        // El servicio decide: un email vacío o sin verificar se rechaza con el mismo 403 de siempre.
        var provisioned = await ownerProvisioning.ProvisionOwnerAsync(
            Provider,
            subject,
            email,
            emailVerified,
            cancellationToken);
        if (provisioned.IsDenied)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "A verified email is required to register a tenant.",
                detail: provisioned.DenialReason);
        }

        var ownerUserId = provisioned.UserId!.Value;

        var tenantId = await tenantRegistration.RegisterOwnerTenantAsync(
            ownerUserId,
            data,
            httpContext.TraceIdentifier,
            cancellationToken);

        // El owner nuevo queda autenticado de acá en adelante — el frontend navega
        // directo a la página de configuración del tenant después de registrar, y eso
        // necesita una sesión viva (ver AuthSessionEndpoints.EstablishAsync, el mismo paso).
        var issued = await sessionService.IssueAsync(
            ownerUserId,
            httpContext.Request.Headers.UserAgent.ToString(),
            httpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken);
        SessionCookieWriter.Append(httpContext, sessionOptions.Value, environment, issued);

        return Results.Created(
            $"/api/v1/tenants/{tenantId}/settings",
            new RegisterTenantResponse(tenantId, ownerUserId));
    }

    // Public signup asks only for the organization name and the person's name; the identifier is
    // generated and the rest is tenant configuration that lives in /settings. The optional fields
    // stay for the integration harnesses that still post them.
    private const string DefaultCulture = "es-CO";
    private const string DefaultTimeZone = "America/Bogota";
    private const string DefaultDateFormat = "dd/MM/yyyy";

    internal static bool IsEnabled(IConfiguration configuration) =>
        configuration.GetValue<bool>(FlagKey);

    // El mismo 403 en los dos registros públicos: un cliente no distingue por cuál entró.
    internal static IResult SignupDisabledProblem() =>
        Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Public tenant registration is disabled.");

    internal static TenantRegistrationData ToRegistrationData(
        string displayName,
        string? slug,
        string? culture,
        string? timeZone,
        string? dateFormat,
        string? language = null,
        string? ownerName = null) =>
        new(
            displayName,
            // Ausente es vacío: el alta lo genera del nombre.
            slug ?? string.Empty,
            string.IsNullOrWhiteSpace(culture) ? DefaultCulture : culture,
            string.IsNullOrWhiteSpace(timeZone) ? DefaultTimeZone : timeZone,
            string.IsNullOrWhiteSpace(dateFormat) ? DefaultDateFormat : dateFormat,
            // Vacío cuenta como ausente: el selector del registro puede mandar "" sin elegir. Va con
            // nombre: el parámetro posicional que sigue a DateFormat es Country.
            Language: string.IsNullOrWhiteSpace(language) ? null : language,
            OwnerName: ownerName);
}

public sealed record RegistrationPolicyResponse(bool PublicTenantSignupEnabled);

public sealed record RegisterTenantRequest(
    string DisplayName,
    // Spec 2026-12-08: ausente o vacío, se genera del nombre.
    string? Slug = null,
    string? DefaultCulture = null,
    string? TimeZone = null,
    string? DateFormat = null,
    // Spec 2026-11-22 (i18n): es-419 | es-ES; ausente o vacío es es-419.
    string? Language = null,
    // El nombre de la persona dueña; queda en su membresía.
    string? OwnerName = null);

public sealed record RegisterTenantResponse(Guid TenantId, Guid OwnerUserId);
