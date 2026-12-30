namespace Modules.Pos.Domain.Restaurant;

/// <summary>
/// La configuración del restaurante de un tenant (spec 909): una fila, o ninguna, que es «nada excluido». Guarda las categorías
/// tal como se eligieron, sin expandir las hijas: una hija creada después queda excluida igual.
/// </summary>
public sealed class RestaurantSettings
{
    private List<Guid> _kitchenExcludedCategoryIds = [];

    private RestaurantSettings()
    {
    }

    public Guid TenantId { get; private set; }

    /// <summary>Se guarda como <c>uuid[]</c> por el campo: EF mapea listas, no listas de sólo lectura.</summary>
    public IReadOnlyList<Guid> KitchenExcludedCategoryIds => _kitchenExcludedCategoryIds;

    /// <summary>La propina que se sugiere sobre el valor sin impuestos (spec 911); 0 la quita.</summary>
    public decimal SuggestedTipPercentage { get; private set; } = RestaurantLimits.DefaultSuggestedTipPercentage;

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Sin exclusiones. No guarda nada: leer no crea la fila.</summary>
    public static RestaurantSettings CreateDefault(Guid tenantId) => new() { TenantId = tenantId };

    /// <returns><c>false</c> si el conjunto es el mismo.</returns>
    public bool Replace(IReadOnlyCollection<Guid> kitchenExcludedCategoryIds, DateTimeOffset now)
    {
        var next = kitchenExcludedCategoryIds.Distinct().ToList();
        if (next.ToHashSet().SetEquals(_kitchenExcludedCategoryIds))
        {
            return false;
        }

        _kitchenExcludedCategoryIds = next;
        UpdatedAt = now;
        return true;
    }

    /// <summary>El rango lo comprueba el validador del caso de uso.</summary>
    /// <returns><c>false</c> si es el mismo.</returns>
    public bool ChangeSuggestedTip(decimal percentage, DateTimeOffset now)
    {
        if (percentage == SuggestedTipPercentage)
        {
            return false;
        }

        SuggestedTipPercentage = percentage;
        UpdatedAt = now;
        return true;
    }
}
