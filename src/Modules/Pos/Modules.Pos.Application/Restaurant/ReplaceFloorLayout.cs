using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <param name="ExpectedVersion">La del If-Match; 0 es el primer guardado.</param>
public sealed record ReplaceFloorLayoutCommand(Guid TenantId, long ExpectedVersion, FloorLayoutRequest Layout)
    : ICommand<FloorDto>;

/// <summary>Reglas de forma (spec 905): responden por campo. Las de negocio viven en <see cref="Floor.Replace"/>.</summary>
public sealed class ReplaceFloorLayoutValidator : AbstractValidator<ReplaceFloorLayoutCommand>
{
    private const string NullCharacterMessage = "The name does not accept the null character.";

    public ReplaceFloorLayoutValidator()
    {
        // Con una lista pasada del tope sólo se reporta el tope: no se valida pieza por pieza lo que igual se rechaza.
        RuleFor(command => command.Layout.Zones)
            .Must(zones => Fits(zones, RestaurantLimits.MaxZones))
            .WithMessage($"A floor accepts at most {RestaurantLimits.MaxZones} zones.")
            .OverridePropertyName("zones");
        RuleFor(command => command.Layout.Tables)
            .Must(tables => Fits(tables, RestaurantLimits.MaxTables))
            .WithMessage($"A floor accepts at most {RestaurantLimits.MaxTables} tables.")
            .OverridePropertyName("tables");
        RuleFor(command => command.Layout.Elements)
            .Must(elements => Fits(elements, RestaurantLimits.MaxElements))
            .WithMessage($"A floor accepts at most {RestaurantLimits.MaxElements} elements.")
            .OverridePropertyName("elements");

        When(command => WithinLimits(command.Layout), () =>
        {
            RuleFor(command => command.Layout.WidthM)
                .InclusiveBetween(RestaurantLimits.MinRoomSideM, RestaurantLimits.MaxRoomSideM)
                .OverridePropertyName("widthM");
            RuleFor(command => command.Layout.LengthM)
                .InclusiveBetween(RestaurantLimits.MinRoomSideM, RestaurantLimits.MaxRoomSideM)
                .OverridePropertyName("lengthM");

            RuleFor(command => command.Layout.Zones).NotNull().OverridePropertyName("zones");
            RuleFor(command => command.Layout.Tables).NotNull().OverridePropertyName("tables");
            RuleFor(command => command.Layout.Elements).NotNull().OverridePropertyName("elements");

            RuleForEach(command => command.Layout.Zones).NotNull().OverridePropertyName("zones").ChildRules(zone =>
            {
                zone.RuleFor(value => value.Id).NotEmpty();
                zone.RuleFor(value => value.Name).NotEmpty()
                    .Must(FitsInName).WithMessage($"The name accepts at most {RestaurantLimits.NameMaxLength} characters.")
                    .Must(HasNoNullCharacter).WithMessage(NullCharacterMessage);
                zone.RuleFor(value => value.WidthM).InclusiveBetween(RestaurantLimits.MinPieceSideM, RestaurantLimits.MaxPieceSideM);
                zone.RuleFor(value => value.DepthM).InclusiveBetween(RestaurantLimits.MinPieceSideM, RestaurantLimits.MaxPieceSideM);
                zone.RuleFor(value => value.FloorStyle).Must(IsNameOf<FloorStyle>).WithMessage("Unknown floor style.");
            });

            RuleForEach(command => command.Layout.Tables).NotNull().OverridePropertyName("tables").ChildRules(table =>
            {
                table.RuleFor(value => value.Id).NotEmpty();
                table.RuleFor(value => value.Name).NotEmpty()
                    .Must(FitsInName).WithMessage($"The name accepts at most {RestaurantLimits.NameMaxLength} characters.")
                    .Must(HasNoNullCharacter).WithMessage(NullCharacterMessage);
                table.RuleFor(value => value.Seats).InclusiveBetween(RestaurantLimits.MinSeats, RestaurantLimits.MaxSeats);
                table.RuleFor(value => value.Shape).Must(IsNameOf<TableShape>).WithMessage("Unknown table shape.");
                table.RuleFor(value => value.WidthM).InclusiveBetween(RestaurantLimits.MinPieceSideM, RestaurantLimits.MaxPieceSideM);
                table.RuleFor(value => value.DepthM).InclusiveBetween(RestaurantLimits.MinPieceSideM, RestaurantLimits.MaxPieceSideM);
                table.RuleFor(value => value.RotationDeg)
                    .InclusiveBetween(-RestaurantLimits.MaxRotationDeg, RestaurantLimits.MaxRotationDeg);
            });

            RuleForEach(command => command.Layout.Elements).NotNull().OverridePropertyName("elements").ChildRules(element =>
            {
                element.RuleFor(value => value.Id).NotEmpty();
                element.RuleFor(value => value.Name)
                    .Must(FitsInName).WithMessage($"The name accepts at most {RestaurantLimits.NameMaxLength} characters.")
                    .Must(HasNoNullCharacter).WithMessage(NullCharacterMessage);
                element.RuleFor(value => value.Kind).Must(IsNameOf<FloorElementKind>).WithMessage("Unknown element kind.");
                element.RuleFor(value => value.WidthM).InclusiveBetween(RestaurantLimits.MinPieceSideM, RestaurantLimits.MaxPieceSideM);
                element.RuleFor(value => value.DepthM).InclusiveBetween(RestaurantLimits.MinPieceSideM, RestaurantLimits.MaxPieceSideM);
                element.RuleFor(value => value.RotationDeg)
                    .InclusiveBetween(-RestaurantLimits.MaxRotationDeg, RestaurantLimits.MaxRotationDeg);
            });

            // El id de cada pieza lo pone el cliente y es único en todo el cuerpo (D-4).
            RuleFor(command => command.Layout).Custom((layout, context) =>
            {
                var seen = new HashSet<Guid>();

                void Check(IEnumerable<Guid?>? ids, string list)
                {
                    var index = 0;
                    foreach (var id in ids ?? [])
                    {
                        if (id is { } value && value != Guid.Empty && !seen.Add(value))
                        {
                            context.AddFailure($"{list}[{index}].id", "Another piece already uses this id.");
                        }

                        index++;
                    }
                }

                Check(layout.Zones?.Select(zone => zone?.Id), "zones");
                Check(layout.Tables?.Select(table => table?.Id), "tables");
                Check(layout.Elements?.Select(element => element?.Id), "elements");
            });
        });
    }

    private static bool WithinLimits(FloorLayoutRequest layout) =>
        Fits(layout.Zones, RestaurantLimits.MaxZones)
        && Fits(layout.Tables, RestaurantLimits.MaxTables)
        && Fits(layout.Elements, RestaurantLimits.MaxElements);

    // Una lista ausente la reporta NotNull, no el tope.
    private static bool Fits<TPiece>(IReadOnlyCollection<TPiece>? pieces, int max) => pieces is null || pieces.Count <= max;

    // PostgreSQL no guarda el carácter NUL en un texto: sin esta regla el guardado responde 500.
    private static bool HasNoNullCharacter(string? name) => name is null || !name.Contains('\0', StringComparison.Ordinal);

    private static bool FitsInName(string? name) => name is null || name.Trim().Length <= RestaurantLimits.NameMaxLength;

    // Por nombre exacto: Enum.TryParse aceptaría "0" y "Round,Square".
    private static bool IsNameOf<TEnum>(string? value)
        where TEnum : struct, Enum =>
        value is not null && Enum.GetNames<TEnum>().Contains(value, StringComparer.Ordinal);
}

public sealed class ReplaceFloorLayoutHandler(
    IFloorRepository floors,
    ITableCheckRepository checks,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock,
    IValidator<ReplaceFloorLayoutCommand> validator)
    : ICommandHandler<ReplaceFloorLayoutCommand, FloorDto>
{
    public async Task<FloorDto> HandleAsync(ReplaceFloorLayoutCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.LayoutManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var layout = ToInput(command.Layout);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Candado del salón antes de leer las cuentas: ninguna mesa se abre mientras se quita.
        var stored = await floors.FindAsync(command.TenantId, FloorLock.Update, cancellationToken);
        if ((stored?.Version ?? 0) != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The floor was saved by someone else.");
        }

        var floor = stored ?? Floor.CreateDefault(command.TenantId);
        var openChecks = await checks.ListOpenAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;

        // Un guardado idéntico no sube la versión, no audita y no escribe (D-7).
        if (floor.Replace(layout, openChecks.Select(check => check.TableId).ToHashSet(), now))
        {
            if (stored is null)
            {
                floors.Add(floor);
            }

            auditPublisher.Publish(
                command.TenantId, executionContext.SubjectId, "restaurant.layout.updated", "restaurant_floor",
                command.TenantId.ToString(), "success", [], now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            // Del salón entero: sin checkId. La cocina también, porque puede cambiar un nombre de mesa.
            await realtime.FloorChangedAsync(command.TenantId, null);
            await realtime.KitchenChangedAsync(command.TenantId, null);
        }

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        return FloorMapping.ToDto(floor, openChecks, calendar);
    }

    // El validador ya garantizó las tres listas, los nombres y los enums.
    private static FloorLayoutInput ToInput(FloorLayoutRequest layout) =>
        new(
            layout.WidthM,
            layout.LengthM,
            [.. layout.Zones!.Select(zone => new DiningZoneInput(
                zone.Id, zone.Name!, zone.X, zone.Z, zone.WidthM, zone.DepthM, Enum.Parse<FloorStyle>(zone.FloorStyle!)))],
            [.. layout.Tables!.Select(table => new DiningTableInput(
                table.Id, table.Name!, table.Seats, Enum.Parse<TableShape>(table.Shape!), table.X, table.Z, table.WidthM,
                table.DepthM, table.RotationDeg))],
            [.. layout.Elements!.Select(element => new FloorElementInput(
                element.Id, Enum.Parse<FloorElementKind>(element.Kind!), element.Name, element.X, element.Z, element.WidthM,
                element.DepthM, element.RotationDeg))]);
}
