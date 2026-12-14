namespace Modules.Quotations.Domain;

/// <summary>
/// La copia del punto de recogida que escogió el comprador de la tienda (spec 2026-12-13). Es del pedido: editar o desactivar
/// el punto en los ajustes de la tienda no la cambia, y Quotations no lee la tienda. Los datos llegan ya validados por la tienda,
/// así que un texto vacío o sobre su tope es un error de quien llama.
/// </summary>
public sealed record OrderPickupPoint
{
    public const int NameMaxLength = 120;
    public const int AddressMaxLength = 200;
    public const int CityNameMaxLength = 120;
    public const int ScheduleMaxLength = 200;

    public OrderPickupPoint(string name, string address, string cityName, string schedule)
    {
        Name = Normalize(name, NameMaxLength, nameof(name));
        Address = Normalize(address, AddressMaxLength, nameof(address));
        CityName = Normalize(cityName, CityNameMaxLength, nameof(cityName));
        Schedule = Normalize(schedule, ScheduleMaxLength, nameof(schedule));
    }

    public string Name { get; }

    public string Address { get; }

    public string CityName { get; }

    public string Schedule { get; }

    private static string Normalize(string value, int maxLength, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength
            ? trimmed
            : throw new ArgumentException($"The value cannot exceed {maxLength} characters.", parameterName);
    }
}
