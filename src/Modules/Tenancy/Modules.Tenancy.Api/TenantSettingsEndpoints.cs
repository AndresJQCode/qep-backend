using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Api;

public static class TenantSettingsEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded version is required.";
    private const string ETagRequired = "A valid If-Match header containing the loaded section etag is required.";

    private static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, IfMatchRequired);

    private static string RequireETag(HttpContext httpContext) =>
        IfMatchPrecondition.RequireOpaque(httpContext.Request.Headers.IfMatch, ETagRequired);

    public static IEndpointRouteBuilder MapTenantSettingsEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/settings")
            .WithTags("Tenant settings");

        group.MapGet("/", GetAsync)
            .RequireAuthorization(TenancyPermissions.SettingsRead)
            .Produces<TenantSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/", UpdateAsync)
            .RequireAuthorization(TenancyPermissions.SettingsUpdate)
            .Accepts<UpdateTenantSettingsRequest>("application/json")
            .Produces<TenantSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-09-19: el archivo ya sube por el pipeline de Storage (POST /files, PUT
        // prefirmado, complete); este endpoint sólo lo asigna. Mismo permiso y mismo If-Match
        // obligatorio que el PUT de arriba — administrar el tenant es una sola autoridad.
        group.MapPut("/logo", SetLogoAsync)
            .RequireAuthorization(TenancyPermissions.SettingsUpdate)
            .Accepts<SetTenantLogoRequest>("application/json")
            .Produces<TenantSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapDelete("/logo", RemoveLogoAsync)
            .RequireAuthorization(TenancyPermissions.SettingsUpdate)
            .Produces<TenantSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-11-30: cada card de /settings guarda sola. If-Match es el etag de su sección
        // (`sectionETags`), no la versión: un cambio en otra card, en el estado del tenant o en una
        // sección ajena no produce un 412 acá. Las rutas de arriba siguen para el frontend desplegado.
        MapSectionWrite(group.MapPut("/identity", UpdateIdentityAsync))
            .Accepts<UpdateTenantIdentityRequest>("application/json");
        MapSectionWrite(group.MapPut("/identity/logo", SetIdentityLogoAsync))
            .Accepts<SetTenantLogoRequest>("application/json");
        MapSectionWrite(group.MapDelete("/identity/logo", RemoveIdentityLogoAsync));
        MapSectionWrite(group.MapPut("/regional", UpdateRegionalAsync))
            .Accepts<UpdateTenantRegionalSettingsRequest>("application/json");
        MapSectionWrite(group.MapPut("/customers", UpdateCustomerRequirementsAsync))
            .Accepts<UpdateTenantCustomerRequirementsRequest>("application/json");
        MapSectionWrite(group.MapPut("/appearance", UpdateAppearanceAsync))
            .Accepts<UpdateTenantAppearanceRequest>("application/json");

        // Spec 2026-10-27: la regla de redondeo de precios por moneda. Sin If-Match: la regla no es parte
        // del agregado Tenant (no sube su versión), y el PUT reemplaza la lista entera.
        group.MapGet("/price-rounding", GetPriceRoundingAsync)
            .RequireAuthorization(TenancyPermissions.SettingsRead)
            .Produces<PriceRoundingSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/price-rounding", UpdatePriceRoundingAsync)
            .RequireAuthorization(TenancyPermissions.SettingsUpdate)
            .Accepts<UpdatePriceRoundingRequest>("application/json")
            .Produces<PriceRoundingSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> GetPriceRoundingAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var settings = await dispatcher.QueryAsync(
            new GetPriceRoundingQuery(new TenantId(tenantId)),
            cancellationToken);
        return Results.Ok(PriceRoundingSettingsResponse.From(settings));
    }

    private static async Task<IResult> UpdatePriceRoundingAsync(
        Guid tenantId,
        UpdatePriceRoundingRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var settings = await dispatcher.SendAsync(
            new UpdatePriceRoundingCommand(
                new TenantId(tenantId),
                request.Currencies?
                    .Select(currency => new CurrencyPriceRoundingInput(
                        currency.Currency, currency.Decimals, currency.Mode))
                    .ToArray()),
            cancellationToken);
        return Results.Ok(PriceRoundingSettingsResponse.From(settings));
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var settings = await dispatcher.QueryAsync(
            new GetTenantSettingsQuery(new TenantId(tenantId)),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> UpdateAsync(
        Guid tenantId,
        UpdateTenantSettingsRequest request,
        IRequestDispatcher dispatcher,
        ITenantDirectory tenantDirectory,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = RequireVersion(httpContext);

        // Ventana de despliegue: un frontend anterior a la moneda y al formato de número no manda
        // esos dos campos. Sin ellos se conserva lo guardado, en vez de un 422 que esa versión no
        // sabe mostrar. El validador del comando sigue exigiendo los dos.
        var defaultCurrency = request.DefaultCurrency;
        var numberFormat = request.NumberFormat;
        if (string.IsNullOrWhiteSpace(defaultCurrency) || string.IsNullOrWhiteSpace(numberFormat))
        {
            var current = await tenantDirectory.GetRegionalSettingsAsync(
                new TenantId(tenantId),
                cancellationToken);
            if (string.IsNullOrWhiteSpace(defaultCurrency))
            {
                defaultCurrency = current?.DefaultCurrency ?? string.Empty;
            }

            if (string.IsNullOrWhiteSpace(numberFormat))
            {
                numberFormat = current?.NumberFormat ?? string.Empty;
            }
        }

        var settings = await dispatcher.SendAsync(
            new UpdateTenantSettingsCommand(
                new TenantId(tenantId),
                request.DisplayName,
                request.DefaultCulture,
                request.TimeZone,
                request.DateFormat,
                defaultCurrency,
                numberFormat,
                request.Country,
                expectedVersion,
                httpContext.TraceIdentifier,
                request.PersonTypeRequirement,
                request.CustomerFieldPolicy,
                request.Language),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> SetLogoAsync(
        Guid tenantId,
        SetTenantLogoRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = RequireVersion(httpContext);

        var settings = await dispatcher.SendAsync(
            new SetTenantLogoCommand(
                new TenantId(tenantId), request.FileId, expectedVersion, httpContext.TraceIdentifier),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> RemoveLogoAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = RequireVersion(httpContext);

        var settings = await dispatcher.SendAsync(
            new RemoveTenantLogoCommand(new TenantId(tenantId), expectedVersion, httpContext.TraceIdentifier),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static RouteHandlerBuilder MapSectionWrite(RouteHandlerBuilder route) =>
        route
            .RequireAuthorization(TenancyPermissions.SettingsUpdate)
            .Produces<TenantSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

    private static async Task<IResult> UpdateIdentityAsync(
        Guid tenantId,
        UpdateTenantIdentityRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var etag = RequireETag(httpContext);
        var settings = await dispatcher.SendAsync(
            new UpdateTenantIdentityCommand(
                new TenantId(tenantId),
                request.DisplayName ?? string.Empty,
                etag,
                httpContext.TraceIdentifier),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> SetIdentityLogoAsync(
        Guid tenantId,
        SetTenantLogoRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var etag = RequireETag(httpContext);
        // ExpectedVersion 0: with the identity etag the handler ignores the version (SetTenantLogoCommand).
        var settings = await dispatcher.SendAsync(
            new SetTenantLogoCommand(
                new TenantId(tenantId), request.FileId, 0, httpContext.TraceIdentifier, ExpectedIdentityETag: etag),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> RemoveIdentityLogoAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var etag = RequireETag(httpContext);
        var settings = await dispatcher.SendAsync(
            new RemoveTenantLogoCommand(
                new TenantId(tenantId), 0, httpContext.TraceIdentifier, ExpectedIdentityETag: etag),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> UpdateRegionalAsync(
        Guid tenantId,
        UpdateTenantRegionalSettingsRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var etag = RequireETag(httpContext);
        var settings = await dispatcher.SendAsync(
            new UpdateTenantRegionalSettingsCommand(
                new TenantId(tenantId),
                request.Country ?? string.Empty,
                request.TimeZone ?? string.Empty,
                request.DateFormat ?? string.Empty,
                request.DefaultCurrency ?? string.Empty,
                request.NumberFormat ?? string.Empty,
                request.Language,
                etag,
                httpContext.TraceIdentifier),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> UpdateCustomerRequirementsAsync(
        Guid tenantId,
        UpdateTenantCustomerRequirementsRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var etag = RequireETag(httpContext);
        var settings = await dispatcher.SendAsync(
            new UpdateTenantCustomerRequirementsCommand(
                new TenantId(tenantId),
                request.PersonTypeRequirement,
                request.CustomerFieldPolicy,
                etag,
                httpContext.TraceIdentifier),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static async Task<IResult> UpdateAppearanceAsync(
        Guid tenantId,
        UpdateTenantAppearanceRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var etag = RequireETag(httpContext);
        var settings = await dispatcher.SendAsync(
            new UpdateTenantAppearanceCommand(
                new TenantId(tenantId),
                request.BrandColor,
                request.ActionColor,
                etag,
                httpContext.TraceIdentifier),
            cancellationToken);
        return SettingsResult(settings, httpContext);
    }

    private static IResult SettingsResult(
        TenantSettingsDto settings,
        HttpContext httpContext)
    {
        httpContext.Response.Headers.ETag = $"\"{settings.Version}\"";
        return Results.Ok(new TenantSettingsResponse(
            settings.TenantId.Value,
            settings.DisplayName,
            settings.DefaultCulture,
            settings.TimeZone,
            settings.DateFormat,
            settings.DefaultCurrency,
            settings.NumberFormat,
            settings.Country,
            settings.Version,
            settings.Logo is { } logo ? new TenantLogoResponse(logo.FileId, logo.Url) : null,
            settings.PersonTypeRequirement,
            CustomerFieldPolicyResponse.From(settings.CustomerFieldPolicy),
            settings.Language,
            new TenantSettingsSectionETagsResponse(
                settings.SectionETags.Identity,
                settings.SectionETags.Regional,
                settings.SectionETags.Customers,
                settings.SectionETags.Appearance),
            new TenantAppearanceResponse(settings.Appearance.BrandColor, settings.Appearance.ActionColor)));
    }
}

public sealed record UpdateTenantSettingsRequest(
    string DisplayName,
    string DefaultCulture,
    string TimeZone,
    string DateFormat,
    string? DefaultCurrency,
    string? NumberFormat,
    string? Country,
    string? PersonTypeRequirement = null,
    CustomerFieldPolicyInput? CustomerFieldPolicy = null,
    // Null keeps the stored language: a frontend older than the field does not send it (spec 2026-11-22).
    string? Language = null);

public sealed record SetTenantLogoRequest(Guid FileId);

// Spec 2026-11-30: one body per card. A missing required key binds to null and the command validator answers
// 422 validation.failed with the field in `errors`, which the card knows how to show.
public sealed record UpdateTenantIdentityRequest(string? DisplayName);

public sealed record UpdateTenantRegionalSettingsRequest(
    string? Country,
    string? TimeZone,
    string? DateFormat,
    string? DefaultCurrency,
    string? NumberFormat,
    // Null keeps the stored language: the card only sends it when the app knows the stored one.
    string? Language = null);

// Each null keeps what is stored.
public sealed record UpdateTenantCustomerRequirementsRequest(
    string? PersonTypeRequirement = null,
    CustomerFieldPolicyInput? CustomerFieldPolicy = null);

// Spec 2026-12-12: unlike /customers, null does not keep what is stored — the two nulls mean the company set no
// colors, and a missing key binds to null.
public sealed record UpdateTenantAppearanceRequest(string? BrandColor = null, string? ActionColor = null);

public sealed record UpdatePriceRoundingRequest(IReadOnlyList<CurrencyPriceRoundingRequest>? Currencies);

public sealed record CurrencyPriceRoundingRequest(string Currency, int Decimals, string Mode);

public sealed record PriceRoundingSettingsResponse(IReadOnlyList<CurrencyPriceRoundingResponse> Currencies)
{
    public static PriceRoundingSettingsResponse From(PriceRoundingSettingsDto settings) =>
        new(settings.Currencies
            .Select(currency => new CurrencyPriceRoundingResponse(
                currency.Currency, currency.Decimals, currency.Mode, currency.MaxDecimals, currency.IsDefault))
            .ToArray());
}

/// <summary>`MaxDecimals` e `IsDefault` viajan resueltos (regla BFF del repo): el select de decimales
/// de cada fila no conoce el catálogo, y «sin configurar» no se deduce de `Decimals` y `Mode`. El porqué
/// completo está en `CurrencyPriceRoundingDto`. Spec 2026-10-27.</summary>
public sealed record CurrencyPriceRoundingResponse(
    string Currency, int Decimals, string Mode, int MaxDecimals, bool IsDefault);

/// <summary>`Url` viaja resuelta (regla BFF del repo): el sidebar necesita un `src` listo, no una
/// clave que armar con una base que el navegador no conoce. Sólo es `null` si el bucket público se
/// desconfiguró después de asignar el logo; `FileId` viaja igual para que la pantalla ofrezca
/// quitar y no subir (spec 2026-09-19, § Contrato).</summary>
public sealed record TenantLogoResponse(Guid FileId, string? Url);

public sealed record TenantSettingsResponse(
    Guid TenantId,
    string DisplayName,
    string DefaultCulture,
    string TimeZone,
    string DateFormat,
    string DefaultCurrency,
    string NumberFormat,
    /// <summary>ISO-3166-1 alpha-2. El frontend tiene la lista de nombres (la misma del alta de
    /// clientes); el backend sólo guarda el código.</summary>
    string Country,
    long Version,
    TenantLogoResponse? Logo,
    /// <summary>`Never` | `OnCustomerSave` | `OnOrderApproval`: lo guardado, no lo efectivo
    /// (`/auth/me` publica el efectivo). Spec 2026-10-26. `OnOrderApproval` significa, desde spec
    /// 2026-11-10, «al marcar pagado y al facturar»; el nombre no cambia.</summary>
    string PersonTypeRequirement,
    CustomerFieldPolicyResponse CustomerFieldPolicy,
    /// <summary>`es-419` | `es-ES` (spec 2026-11-22, i18n): el idioma de quien no eligió uno propio.
    /// El diccionario de cada uno es del frontend; el backend sólo guarda el código. No es el formato
    /// regional: los separadores y la fecha siguen en `NumberFormat` y `DateFormat`.</summary>
    string Language,
    /// <summary>El If-Match de cada card de `/settings` (spec 2026-11-30). Viajan resueltos (regla BFF): la
    /// pantalla guarda cada card con su propio token y no puede calcularlo, y con `Version` dos administradores
    /// que editan cards distintas chocarían en un 412.</summary>
    TenantSettingsSectionETagsResponse SectionETags,
    TenantAppearanceResponse Appearance);

/// <summary>Opacos para el frontend, sólo `[A-Za-z0-9_-]`. `Identity` cubre el nombre y el logo. Suspender,
/// reactivar o cambiar otra sección no mueven el de ésta (spec 2026-11-30).</summary>
public sealed record TenantSettingsSectionETagsResponse(
    string Identity,
    string Regional,
    string Customers,
    string Appearance);

/// <summary>Los Colores de la empresa (spec 2026-12-12), `#RRGGBB` en mayúsculas. Viajan siempre (regla BFF), también con
/// los dos `null`, que significan «sin colores» (el backoffice pinta Botánica): un campo ausente obligaría a la
/// pantalla a distinguir «no configurado» de «no vino».</summary>
public sealed record TenantAppearanceResponse(string? BrandColor, string? ActionColor);

/// <summary>Qué datos del cliente exige el tenant y cuándo (spec 2026-11-09).</summary>
public sealed record CustomerFieldPolicyResponse(FieldRequirementResponse Document, FieldRequirementResponse City)
{
    public static CustomerFieldPolicyResponse From(CustomerFieldPolicy policy) =>
        new(FieldRequirementResponse.From(policy.Document), FieldRequirementResponse.From(policy.City));
}

public sealed record FieldRequirementResponse(bool OnCustomerSave, bool OnBilling)
{
    public static FieldRequirementResponse From(FieldRequirement requirement) =>
        new(requirement.OnCustomerSave, requirement.OnBilling);
}
