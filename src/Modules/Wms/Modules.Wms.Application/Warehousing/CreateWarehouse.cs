using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado (S25): el request no se anida en el comando, así la clave del mapa <c>errors</c> es <c>Code</c> y no
/// <c>Request.Code</c>, que es el campo que el formulario sabe marcar.</summary>
public sealed record CreateWarehouseCommand(
    Guid TenantId,
    string Code,
    string Name,
    Guid? CityId,
    string Country,
    string? CityName,
    Guid? RegionId) : ICommand<WarehouseDto>, IWarehouseLocalityCommand
{
    public static CreateWarehouseCommand From(Guid tenantId, CreateWarehouseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Un campo ausente llega null aunque el record lo declare no nulo: se vuelve vacío para que lo atrape el validador.
        // CityName y RegionId pasan crudos: el validador tiene que ver el valor que llegó.
        return new(
            tenantId,
            request.Code ?? string.Empty,
            request.Name ?? string.Empty,
            request.CityId,
            WarehouseLocalityRules.CountryOrColombia(request.Country),
            request.CityName,
            request.RegionId);
    }
}

/// <summary>El dominio lanza <see cref="ArgumentException"/> con un nombre vacío o largo, y eso sería un 500: el validador cubre
/// esos casos para que sean 422 <c>validation.failed</c> con el campo. El formato del código (P-4) lo valida el dominio, que da
/// <c>wms.warehouse.code_invalid</c>.</summary>
public sealed class CreateWarehouseValidator : AbstractValidator<CreateWarehouseCommand>
{
    public CreateWarehouseValidator()
    {
        RuleFor(command => command.Code).MustBeAWarehouseCode();
        RuleFor(command => command.Name).MustBeAWarehouseName();
        Include(new WarehouseLocalityRules());
    }
}

/// <summary>Lo que el alta y la edición de una bodega tienen en común para ubicarla (spec 2026-12-05, país de la bodega), con
/// propiedades planas: las claves del mapa <c>errors</c> quedan <c>Country</c>, <c>CityId</c>, <c>CityName</c> y <c>RegionId</c>.</summary>
public interface IWarehouseLocalityCommand
{
    string Country { get; }

    Guid? CityId { get; }

    string? CityName { get; }

    Guid? RegionId { get; }
}

/// <summary>
/// Los carriles por país, escritos una vez y compartidos por <c>Include()</c> en el alta y la edición, como
/// <c>SupplierWriteRules</c>. El dominio hace cumplir las mismas reglas con una <see cref="ArgumentException"/> (sería un 500); el
/// validador existe para que la respuesta sea 422 <c>validation.failed</c> con el campo que el formulario marca. Que la ciudad o la
/// región existan lo resuelve el handler contra Geography.
/// </summary>
internal sealed class WarehouseLocalityRules : AbstractValidator<IWarehouseLocalityCommand>
{
    public WarehouseLocalityRules()
    {
        // Dos RuleFor: el When() gobierna toda la cadena que lo precede, y un NotEmpty() delante del Length quedaría apagado con
        // el país vacío.
        RuleFor(command => command.Country).NotEmpty();
        RuleFor(command => command.Country)
            .Must(country => country.Trim() is { Length: Warehouse.CountryLength } trimmed && trimmed.All(char.IsAsciiLetter))
            .WithMessage($"The country must be an ISO-3166-1 alpha-2 code ({Warehouse.CountryLength} letters).")
            .When(command => !string.IsNullOrWhiteSpace(command.Country));

        // Colombia: la ciudad va por CityId (DIVIPOLA) y el departamento sale de ella.
        RuleFor(command => command.CityName)
            .Null()
            .WithMessage("A Colombian warehouse takes its city from cityId, not from a written name.")
            .When(IsColombian);
        RuleFor(command => command.RegionId)
            .Null()
            .WithMessage("A Colombian warehouse takes its department from the city, not from a region id.")
            .When(IsColombian);

        // Fuera de Colombia: ciudad escrita y región de Geography, las dos opcionales (D-2).
        RuleFor(command => command.CityId)
            .Null()
            .WithMessage("A warehouse outside Colombia has no DIVIPOLA city: write the city name.")
            .When(command => !IsColombian(command));
        RuleFor(command => command.CityName)
            .Must(cityName => cityName is null || cityName.Trim().Length <= Warehouse.CityNameMaxLength)
            .WithMessage($"The city name has at most {Warehouse.CityNameMaxLength} characters.")
            .When(command => !IsColombian(command));
        RuleFor(command => command.RegionId)
            .NotEqual(Guid.Empty)
            .When(command => !IsColombian(command));
    }

    /// <summary>Regla 1: un país ausente o en blanco es <c>CO</c> (la SPA vieja y Android no lo mandan); si viene, se recorta y el
    /// validador decide si sirve.</summary>
    public static string CountryOrColombia(string? country) =>
        string.IsNullOrWhiteSpace(country) ? Warehouse.ColombiaCountryCode : country.Trim();

    private static bool IsColombian(IWarehouseLocalityCommand command) =>
        string.Equals(command.Country?.Trim(), Warehouse.ColombiaCountryCode, StringComparison.OrdinalIgnoreCase);
}

internal static class WarehouseRules
{
    public static IRuleBuilderOptions<T, string> MustBeAWarehouseCode<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(code => !string.IsNullOrWhiteSpace(code) && code.Trim().Length <= Warehouse.CodeMaxLength)
            .WithMessage($"The code is required and has at most {Warehouse.CodeMaxLength} characters.");

    public static IRuleBuilderOptions<T, string> MustBeAWarehouseName<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= Warehouse.NameMaxLength)
            .WithMessage($"The name is required and has at most {Warehouse.NameMaxLength} characters.");

    /// <summary>Una ciudad que Geography no conoce es 422 y no una FK rota: Wms no tiene FK hacia otro esquema.</summary>
    public static async Task EnsureCityAsync(IWmsGeographyReader geography, Guid? cityId, CancellationToken cancellationToken)
    {
        if (cityId is not { } id)
        {
            return;
        }

        var cities = await geography.FindCitiesAsync([id], cancellationToken);
        if (!cities.ContainsKey(id))
        {
            throw new WmsDomainException(WmsErrorCodes.WarehouseCityUnknown, "The city does not exist.");
        }
    }

    /// <summary>
    /// Spec 2026-12-05 §4.2: la región de una bodega fuera de Colombia tiene que existir en Geography y ser de ese país. Como en
    /// proveedores (<c>SupplierMapping</c>), un país sin catálogo y el id de un departamento colombiano mandado como región (lo que
    /// devuelve <c>GET /countries/CO/regions</c>) fallan igual que uno inexistente. Sin región no consulta.
    /// </summary>
    public static async Task EnsureRegionAsync(
        IWmsGeographyReader geography, string country, Guid? regionId, CancellationToken cancellationToken)
    {
        if (regionId is not { } id)
        {
            return;
        }

        var regions = await geography.FindRegionsAsync([id], cancellationToken);
        if (!regions.TryGetValue(id, out var region)
            || !string.Equals(region.CountryCode, country.Trim().ToUpperInvariant(), StringComparison.Ordinal))
        {
            throw new WmsDomainException(
                WmsErrorCodes.WarehouseRegionUnknown, "The region does not exist or does not belong to the country.");
        }
    }

    /// <summary>El valor del dominio desde el comando; la normalización (mayúsculas, recorte, vacío a nulo) la hace el dominio.</summary>
    public static WarehouseLocality ToLocality(this IWarehouseLocalityCommand command) =>
        new(command.Country, command.CityId, command.CityName, command.RegionId);
}

/// <summary>Crea la bodega con sus cuatro virtuales y la zona de recepción (RF-003), y la audita en la misma transacción.</summary>
public sealed class CreateWarehouseHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWmsGeographyReader geography,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<CreateWarehouseCommand> validator)
    : ICommandHandler<CreateWarehouseCommand, WarehouseDto>
{
    public async Task<WarehouseDto> HandleAsync(CreateWarehouseCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.WarehouseManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        await WarehouseRules.EnsureCityAsync(geography, command.CityId, cancellationToken);
        await WarehouseRules.EnsureRegionAsync(geography, command.Country, command.RegionId, cancellationToken);

        var now = clock.UtcNow;
        var warehouse = Warehouse.Create(WarehouseId.New(), command.TenantId, command.Code, command.Name, command.ToLocality(), now);
        warehouses.Add(warehouse);

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            WarehouseCreated,
            Resources.Warehouse,
            warehouse.Id.Value.ToString(),
            new Dictionary<string, string?>
            {
                ["code"] = warehouse.Code,
                ["name"] = warehouse.Name,
                ["cityId"] = warehouse.CityId?.ToString(),
                ["country"] = warehouse.Country,
                ["cityName"] = warehouse.CityName,
                ["regionId"] = warehouse.RegionId?.ToString(),
            },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await WarehouseDtoMapper.ToDtoAsync(warehouse, geography, cancellationToken);
    }
}
