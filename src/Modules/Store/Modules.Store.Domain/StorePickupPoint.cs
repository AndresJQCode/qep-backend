namespace Modules.Store.Domain;

/// <summary>
/// Un lugar de la tienda donde el comprador recoge su pedido. El pedido guarda una copia: editarlo o desactivarlo no cambia los
/// pedidos ya hechos. No es una sede de Agenda, un centro de trabajo de RR. HH. ni una bodega de WMS.
/// </summary>
public sealed record StorePickupPoint(
    Guid Id,
    string Name,
    string Address,
    string Country,
    Guid? DepartmentId,
    string? DepartmentName,
    Guid? CityId,
    string CityName,
    string Schedule,
    bool IsActive)
{
    public const int NameMaxLength = 120;

    public const int AddressMaxLength = 200;

    public const int ScheduleMaxLength = 200;

    /// <param name="place">El carril de ciudad, ya validado.</param>
    public static StorePickupPoint Create(
        Guid id, string name, string address, StorePlace place, string schedule, bool isActive)
    {
        ArgumentNullException.ThrowIfNull(place);

        return new StorePickupPoint(
            id,
            StoreText.Required(name, NameMaxLength, "El nombre del punto"),
            StoreText.Required(address, AddressMaxLength, "La dirección del punto"),
            place.Country,
            place.DepartmentId,
            place.DepartmentName,
            place.CityId,
            place.CityName,
            StoreText.Required(schedule, ScheduleMaxLength, "El horario del punto"),
            isActive);
    }
}
