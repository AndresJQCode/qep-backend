using System.Security.Claims;
using Bootstrapper.Authentication;
using BuildingBlocks.Domain.Localization;
using Microsoft.AspNetCore.Mvc;
using Modules.Identity.Application;
using Modules.Identity.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Api;

/// <summary>
/// ACC-03. Preferencia de apariencia de la persona autenticada dentro de su tenant activo.
///
/// <para><b>El tenant no viaja en la ruta, y es deliberado.</b> Sale del claim
/// <c>tenant_id</c>, que <see cref="ExternalClaimsTransformation"/> sólo emite después de
/// resolver <c>X-Tenant-Id</c> y comprobar que hay una membresía activa —su
/// <c>ResolvePermissionsAsync</c> devuelve <c>null</c> cuando no la hay—. Dos cosas salen de
/// ahí: la verificación de aislamiento ya está construida y no se duplica, y una ruta sin
/// <c>tenantId</c> no puede desalinearse del tenant autenticado, que es el defecto que este
/// repositorio ya corrigió una vez (<c>fix(CLI-01)</c>).</para>
///
/// <para>No declara permiso del catálogo de Authorization: una persona edita lo suyo, y eso
/// lo resuelve la identidad de la sesión más la membresía. No audita ni emite eventos —una
/// preferencia visual no es una operación sensible y no le interesa a ningún otro módulo—.</para>
/// </summary>
public static class AuthPreferenceEndpoints
{
    public static IEndpointRouteBuilder MapAuthPreferenceEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/auth/preferences")
            .RequireAuthorization()
            .WithTags("Authentication");

        group.MapGet("/", GetAsync)
            .Produces<UserPreferenceResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/", SaveAsync)
            .Accepts<UserPreferenceRequest>("application/json")
            .Produces<UserPreferenceResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-12-02 (preferencias de tabla). Misma resolución de tenant que las rutas de arriba: del claim, nunca de la ruta
        // ni del cuerpo, así que no hay id ajeno que pedir. El orden de las revisiones es tenant, tabla y columnas.
        group.MapGet("/tables/{table}", GetTableAsync)
            .Produces<UserTablePreferenceResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/tables/{table}", SaveTableAsync)
            .Accepts<UserTablePreferenceRequest>("application/json")
            .WithMetadata(new RequestSizeLimitAttribute(TableRequestMaxBytes))
            .Produces<UserTablePreferenceResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/tables/{table}", DeleteTableAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    /// <summary>50 columnas con ids de 32 caracteres son unos 3 KB de JSON. Lo aplica Kestrel: el TestServer no lo ejerce.</summary>
    private const int TableRequestMaxBytes = 16_384;

    private static async Task<IResult> GetTableAsync(
        string table,
        HttpContext httpContext,
        IUserTablePreferenceService tablePreferences,
        CancellationToken cancellationToken)
    {
        if (!TryResolveScope(httpContext, out var userId, out var tenantId))
        {
            return ForbidTenant();
        }

        var columns = await tablePreferences.GetAsync(userId, tenantId, table, cancellationToken);
        return Results.Ok(UserTablePreferenceResponse.From(columns));
    }

    private static async Task<IResult> SaveTableAsync(
        string table,
        UserTablePreferenceRequest? request,
        HttpContext httpContext,
        IUserTablePreferenceService tablePreferences,
        CancellationToken cancellationToken)
    {
        if (!TryResolveScope(httpContext, out var userId, out var tenantId))
        {
            return ForbidTenant();
        }

        // El cuerpo es anulable a propósito: un cuerpo vacío o `null` llega como null y sale 422 con el código de dominio, en vez
        // de un 400 del binder. Los 422 son IdentityDomainException y el mapeo central les da su código, sin mapa `errors`.
        var saved = await tablePreferences.SaveAsync(
            userId,
            tenantId,
            table,
            request?.Columns?.Select(column => column is null ? null : new TableColumnDraft(column.Id, column.Visible)).ToList(),
            cancellationToken);

        return Results.Ok(UserTablePreferenceResponse.From(saved));
    }

    private static async Task<IResult> DeleteTableAsync(
        string table,
        HttpContext httpContext,
        IUserTablePreferenceService tablePreferences,
        CancellationToken cancellationToken)
    {
        if (!TryResolveScope(httpContext, out var userId, out var tenantId))
        {
            return ForbidTenant();
        }

        await tablePreferences.DeleteAsync(userId, tenantId, table, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetAsync(
        HttpContext httpContext,
        IUserPreferenceService preferences,
        ITenantDirectory tenantDirectory,
        CancellationToken cancellationToken)
    {
        if (!TryResolveScope(httpContext, out var userId, out var tenantId))
        {
            return ForbidTenant();
        }

        var preference = await preferences.GetAsync(userId, tenantId, cancellationToken);
        return Results.Ok(await ToResponseAsync(preference, tenantId, tenantDirectory, cancellationToken));
    }

    private static async Task<IResult> SaveAsync(
        UserPreferenceRequest request,
        HttpContext httpContext,
        IUserPreferenceService preferences,
        ITenantDirectory tenantDirectory,
        CancellationToken cancellationToken)
    {
        if (!TryResolveScope(httpContext, out var userId, out var tenantId))
        {
            return ForbidTenant();
        }

        // Los valores inválidos salen como IdentityDomainException desde el dominio y el
        // mapeo central de ApiExceptionHandler los convierte en 422 con su código. Un campo ausente
        // conserva lo guardado (spec 2026-10-14, contrato §2.2); un cuerpo vacío es 422.
        var saved = await preferences.SaveAsync(
            userId,
            tenantId,
            request.ColorScheme,
            request.Mode,
            request.MessageSound,
            request.Language,
            request.CustomColors is null
                ? null
                : new CustomColorsInput(request.CustomColors.BrandColor, request.CustomColors.ActionColor),
            cancellationToken);

        return Results.Ok(await ToResponseAsync(saved, tenantId, tenantDirectory, cancellationToken));
    }

    /// <summary>El idioma efectivo y los colores de la empresa se resuelven acá porque es la primera capa que ve Identity y
    /// Tenancy, con una sola lectura.</summary>
    private static async Task<UserPreferenceResponse> ToResponseAsync(
        UserPreferenceDto preference,
        Guid tenantId,
        ITenantDirectory tenantDirectory,
        CancellationToken cancellationToken)
    {
        var regional = await tenantDirectory.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken);
        return new UserPreferenceResponse(
            preference.ColorScheme,
            preference.Mode,
            preference.MessageSound,
            preference.Language,
            SupportedLanguages.Effective(preference.Language, regional?.Language),
            regional?.CompanyColors is { } colors
                ? new CompanyColorsResponse(colors.BrandColor, colors.ActionColor)
                : null,
            preference.CustomColors is { } custom
                ? new CustomColorsResponse(custom.BrandColor, custom.ActionColor)
                : null);
    }

    private static bool TryResolveScope(
        HttpContext httpContext,
        out Guid userId,
        out Guid tenantId)
    {
        userId = Guid.Empty;
        tenantId = Guid.Empty;

        // `qep_sub` con fallback a `sub`, igual que AuthorizationCatalogEndpoints:59-60 y
        // HttpExecutionContext:17-19. El id interno lo pone la cookie de sesión y lo resuelve
        // ExternalClaimsTransformation; el stub de desarrollo —que es el esquema por defecto en
        // Development, y el que usan las pruebas de integración— sólo pone `sub`. Leer nada más
        // que `qep_sub` deja el endpoint respondiendo 403 en todo el entorno de desarrollo.
        var rawUserId = httpContext.User.FindFirstValue(QepClaimTypes.QepSubject)
            ?? httpContext.User.FindFirstValue(QepClaimTypes.SubjectId);
        var rawTenantId = httpContext.User.FindFirstValue(QepClaimTypes.TenantId);

        return Guid.TryParse(rawUserId, out userId)
            && Guid.TryParse(rawTenantId, out tenantId);
    }

    /// <summary>
    /// `403` genérico: no distingue "no mandaste <c>X-Tenant-Id</c>" de "no sos miembro de
    /// ese tenant". Mismo criterio que el `403` de login, que nunca revela qué existe.
    /// </summary>
    private static IResult ForbidTenant() =>
        Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "No active tenant for this session.");
}

/// <summary><c>Language</c>: ausente o <c>null</c> conserva lo guardado; <c>""</c> vuelve al idioma del
/// tenant; <c>es-419</c> o <c>es-ES</c> lo fijan (spec 2026-11-22, i18n).
///
/// <para><c>CustomColors</c> (spec 2026-12-13): ausente o <c>null</c> conserva los guardados (el binding no distingue
/// las dos formas, así que no hay forma de borrarlos). Presente, los dos colores son obligatorios y en <c>#RRGGBB</c>;
/// se guardan aunque <c>ColorScheme</c> no sea <c>custom</c>.</para></summary>
public sealed record UserPreferenceRequest(
    string? ColorScheme,
    string? Mode,
    bool? MessageSound,
    string? Language = null,
    CustomColorsRequest? CustomColors = null);

/// <summary>Los dos colores del cuerpo, anulables a propósito: un color ausente llega como <c>null</c> y el dominio responde
/// <c>identity.preference.custom_colors.invalid</c>, en vez de un 400 del binder.</summary>
public sealed record CustomColorsRequest(string? BrandColor, string? ActionColor);

/// <summary>Una columna del cuerpo. <c>Id</c> y <c>Visible</c> anulables a propósito: sin eso, un <c>visible</c> ausente se
/// guardaría como <c>false</c>. El dominio rechaza lo que falte.</summary>
public sealed record TableColumnRequest(string? Id, bool? Visible);

/// <summary><c>Columns</c> reemplaza la lista entera y conserva el orden recibido. <c>null</c> o ausente es 422, no un borrado:
/// para restablecer existe <c>DELETE</c>.</summary>
public sealed record UserTablePreferenceRequest(IReadOnlyList<TableColumnRequest?>? Columns);

/// <summary>Una columna guardada, tal como la pantalla la dibuja.</summary>
public sealed record TableColumnResponse(string Id, bool Visible);

/// <summary>
/// <c>Columns</c> es <c>null</c> cuando no hay nada guardado (nunca eligió, o restableció). Es un <c>200</c> con el campo en
/// <c>null</c> y no un <c>404</c>, y el campo viaja siempre (regla BFF): así el cliente distingue «no hay nada guardado» de «el
/// backend es viejo», que es lo único que significa un 404 en esta ruta durante un rollout. Cuando hay lista viaja entera y en
/// el orden en que la pantalla la repinta, también con todas las columnas ocultas.
/// </summary>
public sealed record UserTablePreferenceResponse(IReadOnlyList<TableColumnResponse>? Columns)
{
    public static UserTablePreferenceResponse From(IReadOnlyList<TableColumn>? columns) =>
        new(columns?.Select(column => new TableColumnResponse(column.Id, column.Visible)).ToList());
}

/// <summary>
/// <c>Language</c> es lo guardado (<c>null</c> = «el de la organización»), que es lo que edita el
/// selector del perfil. <c>EffectiveLanguage</c> viaja resuelto (regla BFF): es el diccionario que la
/// pantalla tiene que cargar, y sin él el cliente tendría que pedir también el idioma del tenant, que
/// <c>/settings</c> no le muestra a todo rol.
///
/// <para><c>CompanyColors</c> son los Colores de la empresa, resueltos por el backend. Viajan siempre, con cualquier
/// <c>ColorScheme</c>: así el perfil puede mostrar la muestra de «Colores de la empresa» sin pedir otra cosa. Es
/// <c>null</c> cuando la empresa no configuró colores (o el tenant no tiene fila en Tenancy). Van por acá y no por
/// <c>/settings</c> porque un cajero no tiene <c>tenancy.settings.read</c>.</para>
///
/// <para><c>CustomColors</c> son los Colores personalizados de la persona (spec 2026-12-13). Viajan siempre, con cualquier
/// <c>ColorScheme</c> y también en <c>null</c> (= nunca los guardó): se conservan al pasar a otra paleta, y así la muestra
/// de «Personalizados» del perfil se dibuja sin otra petición.</para>
/// </summary>
public sealed record UserPreferenceResponse(
    string ColorScheme,
    string Mode,
    bool MessageSound,
    string? Language,
    string EffectiveLanguage,
    CompanyColorsResponse? CompanyColors,
    CustomColorsResponse? CustomColors);

/// <summary>Color de marca y Color de acción personalizados de la persona, en <c>#RRGGBB</c> mayúsculas.</summary>
public sealed record CustomColorsResponse(string BrandColor, string ActionColor);

/// <summary>Color de marca (sidebar) y Color de acción (botones, enlaces y activos) de la empresa.</summary>
public sealed record CompanyColorsResponse(string BrandColor, string ActionColor);
