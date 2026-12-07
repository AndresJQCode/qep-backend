namespace Modules.Wms.Application;

// Spec 2026-12-07 (equipos de picking). Los enums viajan por nombre (el diccionario lo tiene el frontend) y las colecciones vuelven
// siempre como arreglo, vacío y nunca null.

/// <summary>
/// <c>InUse</c> lo calcula el backend (¿hay al menos un equipo del tenant con este tipo, en cualquier bodega y estado?) para que la
/// pantalla no ofrezca «Eliminar» sin contar equipos. <c>IsSeed</c> sigue en <c>true</c> aunque la semilla se renombre.
/// </summary>
public sealed record EquipmentTypeDto(Guid Id, string Name, bool IsSeed, bool InUse, long Version);

/// <summary>El catálogo completo del tenant, ordenado por nombre sin distinguir mayúsculas.</summary>
public sealed record EquipmentTypesDto(IReadOnlyList<EquipmentTypeDto> Items);

/// <summary>Cuerpo de <c>POST /equipment-types</c>. El contrato también da <c>version</c>, pero sólo el <c>PUT</c> la compara.</summary>
public sealed record CreateEquipmentTypeRequest(string Name);

/// <summary>Cuerpo de <c>PUT /equipment-types/{id}</c>.</summary>
public sealed record UpdateEquipmentTypeRequest(string Name, long Version);

/// <summary>Puesto base fijo del equipo en el plano (metros desde la esquina del edificio y grados <c>[0, 360)</c>); no es un seguimiento
/// en tiempo real.</summary>
public sealed record EquipmentBasePositionDto(decimal X, decimal Z, decimal RotationDeg);

/// <summary>
/// <c>TypeName</c> viaja en cada equipo para que la lista no cruce con el catálogo de tipos. <c>Restrictions</c> y
/// <c>PickingModes</c> salen sin repetir y en el orden del enum, que es el de las casillas de la pantalla.
/// </summary>
public sealed record EquipmentDto(
    Guid Id,
    string Code,
    string Name,
    Guid TypeId,
    string TypeName,
    int Quantity,
    decimal? MaxWeightKg,
    decimal? MaxVolumeL,
    decimal? LengthCm,
    decimal? WidthCm,
    decimal? HeightCm,
    int? Compartments,
    IReadOnlyList<string> Restrictions,
    IReadOnlyList<string> PickingModes,
    string Status,
    EquipmentBasePositionDto? BasePosition,
    long Version);

/// <summary>Los equipos de una bodega, ordenados por código.</summary>
public sealed record WarehouseEquipmentDto(IReadOnlyList<EquipmentDto> Items);

/// <summary>Cuerpo de <c>POST /warehouses/{id}/equipment</c>: los campos editables. <c>Restrictions</c> y <c>PickingModes</c> pueden
/// venir <c>null</c> (= vacío).</summary>
public sealed record CreateEquipmentRequest(
    string Code,
    string Name,
    Guid TypeId,
    int Quantity,
    decimal? MaxWeightKg,
    decimal? MaxVolumeL,
    decimal? LengthCm,
    decimal? WidthCm,
    decimal? HeightCm,
    int? Compartments,
    IReadOnlyList<string>? Restrictions,
    IReadOnlyList<string>? PickingModes,
    string Status,
    EquipmentBasePositionDto? BasePosition);

/// <summary>Cuerpo de <c>PUT …/equipment/{id}</c>: reemplaza la ficha entera. La bodega no cambia.</summary>
public sealed record UpdateEquipmentRequest(
    string Code,
    string Name,
    Guid TypeId,
    int Quantity,
    decimal? MaxWeightKg,
    decimal? MaxVolumeL,
    decimal? LengthCm,
    decimal? WidthCm,
    decimal? HeightCm,
    int? Compartments,
    IReadOnlyList<string>? Restrictions,
    IReadOnlyList<string>? PickingModes,
    string Status,
    EquipmentBasePositionDto? BasePosition,
    long Version);
