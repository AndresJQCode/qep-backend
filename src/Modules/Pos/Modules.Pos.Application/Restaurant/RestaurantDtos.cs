namespace Modules.Pos.Application.Restaurant;

// Lo que entra en el PUT (spec 905). Los enums llegan como texto: se aceptan sólo por su nombre exacto, nunca por número, y el
// validador lo dice por campo. No llevan zoneId ni estado: los calcula el backend.
public sealed record FloorLayoutRequest(
    decimal WidthM,
    decimal LengthM,
    IReadOnlyList<DiningZoneRequest>? Zones,
    IReadOnlyList<DiningTableRequest>? Tables,
    IReadOnlyList<FloorElementRequest>? Elements);

public sealed record DiningZoneRequest(
    Guid Id, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, string? FloorStyle);

public sealed record DiningTableRequest(
    Guid Id, string? Name, int Seats, string? Shape, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

public sealed record FloorElementRequest(
    Guid Id, string? Kind, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

/// <summary>El salón como lo pinta la pantalla: las listas completas, en el orden guardado, y las cifras ya calculadas.</summary>
public sealed record FloorDto(
    long Version,
    decimal WidthM,
    decimal LengthM,
    IReadOnlyList<DiningZoneDto> Zones,
    IReadOnlyList<DiningTableDto> Tables,
    IReadOnlyList<FloorElementDto> Elements,
    FloorSummaryDto Summary);

public sealed record DiningZoneDto(
    Guid Id, string Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, string FloorStyle);

/// <param name="ZoneId">La zona donde cae el centro de la mesa; la calcula el backend para que la pantalla no repita la regla.</param>
/// <param name="Status"><c>Free</c> u <c>Occupied</c>.</param>
/// <param name="Check">La cuenta abierta, o nulo si la mesa está libre: así la pantalla no la busca aparte.</param>
public sealed record DiningTableDto(
    Guid Id,
    string Name,
    int Seats,
    string Shape,
    decimal X,
    decimal Z,
    decimal WidthM,
    decimal DepthM,
    decimal RotationDeg,
    Guid? ZoneId,
    string Status,
    TableCheckSummaryDto? Check);

public sealed record FloorElementDto(
    Guid Id, string Kind, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

/// <summary>Cifras del salón entero; van calculadas para que la pantalla no las sume.</summary>
public sealed record FloorSummaryDto(int TableCount, int OccupiedTableCount, int GuestCount);

/// <param name="Currency">Nula mientras no se haya enviado ninguna comanda.</param>
/// <param name="Total">Lo consumido, sin los platos cancelados: el salón lo muestra sin traer la cuenta.</param>
public sealed record TableCheckSummaryDto(
    Guid Id,
    int GuestCount,
    DateTimeOffset OpenedAt,
    DateTimeOffset OpenedAtLocal,
    string WaiterName,
    bool HasItems,
    string? Currency,
    decimal Total,
    bool HasReadyItems,
    bool BillRequested);

/// <summary>La cuenta tal como la devuelven abrir, mover, liberar y pedir la cuenta.</summary>
/// <param name="BillRequested">La pidieron y desde entonces no se envió otra comanda (spec 911): el salón la marca para que la caja la vea.</param>
public sealed record TableCheckDto(
    Guid Id,
    Guid TableId,
    string TableName,
    int GuestCount,
    string Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset OpenedAtLocal,
    string WaiterName,
    bool HasItems,
    bool BillRequested);

/// <param name="Created">false en una repetición reconocida: el endpoint responde 200 en vez de 201.</param>
public sealed record TableCheckOpening(TableCheckDto Check, bool Created);

/// <summary>Un plato de la comanda que se envía: sin precio ni nombre, que salen del catálogo.</summary>
public sealed record KitchenRoundItemRequest(Guid VariantId, decimal Quantity, string? Note);

/// <summary>
/// La cuenta entera, como la pinta la pantalla del mesero. El total viene calculado porque los platos cancelados no suman y la
/// pantalla no tiene que repetir esa regla; incluye los impuestos.
/// </summary>
/// <param name="TableName">Con la cuenta abierta, el nombre que la mesa tiene hoy.</param>
/// <param name="Currency">Nula mientras no se haya enviado ninguna comanda.</param>
/// <param name="Rounds">En el orden de envío.</param>
/// <param name="BillRequested">La pidieron y desde entonces no se envió otra comanda (spec 911).</param>
/// <param name="SuggestedTipPercentage">El porcentaje configurado, para rotular la sugerencia sin leer la configuración.</param>
/// <param name="SuggestedTipAmount">La propina sugerida, sobre el valor sin impuestos y con el IVA de la caja abierta de quien pregunta: la pantalla no calcula impuestos. 0 sin comandas.</param>
public sealed record TableCheckDetailDto(
    Guid Id,
    Guid TableId,
    string TableName,
    int GuestCount,
    string Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset OpenedAtLocal,
    string WaiterName,
    bool HasItems,
    string? Currency,
    decimal Total,
    IReadOnlyList<KitchenRoundDto> Rounds,
    bool BillRequested,
    decimal SuggestedTipPercentage,
    decimal SuggestedTipAmount);

/// <param name="Items">En el orden en que se pidieron.</param>
public sealed record KitchenRoundDto(
    Guid Id,
    string WaiterName,
    DateTimeOffset SentAt,
    DateTimeOffset SentAtLocal,
    IReadOnlyList<CheckItemDto> Items);

/// <param name="LineTotal">Un plato cancelado lo conserva para pintarlo tachado, pero no suma en el total de la cuenta.</param>
/// <param name="Status"><c>Sent</c>, <c>Ready</c>, <c>Served</c> o <c>Cancelled</c>.</param>
/// <param name="SkipsKitchen">Sin él, la pantalla pintaría «en cocina» una bebida que nadie prepara.</param>
public sealed record CheckItemDto(
    Guid Id,
    Guid VariantId,
    string ProductName,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    string? Note,
    string Status,
    string? CancelReason,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? CancelledAtLocal,
    bool SkipsKitchen);

/// <param name="Created">false en una repetición reconocida: el endpoint responde 200 en vez de 201.</param>
public sealed record KitchenRoundSending(TableCheckDetailDto Check, bool Created);

/// <summary>La cocina (spec 909): sus comandas, de la más antigua a la más nueva.</summary>
public sealed record KitchenBoardDto(IReadOnlyList<KitchenTicketDto> Rounds);

/// <summary>
/// Una comanda como la prepara la cocina, con los platos tachables. Sin precios: la cocina no los usa y su rol no ve la cuenta.
/// </summary>
/// <param name="Items">Sólo los que pasan por cocina, en el orden en que se pidieron.</param>
public sealed record KitchenTicketDto(
    Guid Id,
    Guid CheckId,
    string TableName,
    string WaiterName,
    DateTimeOffset SentAt,
    DateTimeOffset SentAtLocal,
    IReadOnlyList<KitchenTicketItemDto> Items);

/// <param name="Status"><c>Sent</c>, <c>Ready</c>, <c>Served</c> o <c>Cancelled</c>.</param>
public sealed record KitchenTicketItemDto(Guid Id, string ProductName, decimal Quantity, string? Note, string Status);

/// <summary>Las categorías marcadas como «no pasan por cocina», tal como se eligieron; sus hijas quedan excluidas solas.</summary>
/// <param name="SuggestedTipPercentage">La propina que se sugiere al cobrar (spec 911), de 0 a 10; 10 si nadie la cambió.</param>
public sealed record RestaurantSettingsDto(
    IReadOnlyList<Guid> KitchenExcludedCategoryIds, decimal SuggestedTipPercentage);
