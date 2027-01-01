namespace Modules.Pos.Domain.Restaurant;

/// <summary>Topes y márgenes del salón (spec 905, D-8 y D-20). Acotan el cruce de piezas, que es cuadrático.</summary>
public static class RestaurantLimits
{
    public const decimal DefaultWidthM = 18m;
    public const decimal DefaultLengthM = 12m;

    /// <summary>Lo que una pared, una puerta o una ventana pueden asomarse por fuera: su centro va sobre el borde.</summary>
    public const decimal EdgeToleranceM = 0.20m;

    /// <summary>Tocarse no es cruzarse ni salirse.</summary>
    public const decimal ContactToleranceM = 0.001m;

    public const decimal MinRoomSideM = 2m;
    public const decimal MaxRoomSideM = 100m;
    public const decimal MinPieceSideM = 0.05m;
    public const decimal MaxPieceSideM = 100m;
    public const decimal MaxRotationDeg = 360m;

    public const int MaxZones = 30;
    public const int MaxTables = 200;
    public const int MaxElements = 300;

    public const int NameMaxLength = 40;
    public const int MinSeats = 1;
    public const int MaxSeats = 20;
    public const int MinGuests = 1;
    public const int MaxGuests = 99;

    /// <summary>En cuántas partes iguales se puede dividir una cuenta (spec 913): hasta <see cref="MaxGuests"/>.</summary>
    public const int MinSplitParts = 2;

    /// <summary>La indicación para cocina de un plato.</summary>
    public const int ItemNoteMaxLength = 200;

    /// <summary>La comanda dictada (spec 980), sin contar los espacios de los extremos.</summary>
    public const int DictatedTextMaxLength = 1000;

    /// <summary>Cuánto de lo que dijo el cliente vuelve en cada línea del borrador de comanda.</summary>
    public const int DraftTextMaxLength = 200;

    /// <summary>Cuánto ve cocina un plato cancelado sin entregar, para que no lo prepare (spec 909).</summary>
    public static readonly TimeSpan KitchenCancelledVisibleFor = TimeSpan.FromMinutes(10);

    public const int MaxKitchenExcludedCategories = 500;

    /// <summary>La propina sugerida de una cuenta (spec 911): 10 % si nadie la cambia, y nunca más.</summary>
    public const decimal DefaultSuggestedTipPercentage = 10m;
    public const decimal MaxSuggestedTipPercentage = 10m;
}
