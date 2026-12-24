namespace Modules.Projects.Domain;

/// <summary>
/// Lo que le cuesta a la empresa una hora de un rol, en una moneda, desde una fecha (spec 2026-12-23, tarjeta 672). Raíz propia:
/// <see cref="ProjectRole"/> no la conoce, así que nada de lo que lee roles carga un costo. Se distingue de la tarifa (el valor de venta). Ni el
/// mensaje ni el <c>actualValue</c> de sus excepciones llevan la cifra: llegan al log.
/// </summary>
public sealed class ProjectRoleCost
{
    /// <summary>El mismo tope que la tarifa: las dos columnas son <c>numeric(14,2)</c>.</summary>
    public const decimal MaxHourlyCost = ProjectRole.MaxHourlyRate;

    private ProjectRoleCost()
    {
        Currency = string.Empty;
    }

    public Guid TenantId { get; private set; }

    public Guid RoleId { get; private set; }

    public string Currency { get; private set; }

    public DateOnly EffectiveFrom { get; private set; }

    public decimal HourlyCost { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static ProjectRoleCost Create(
        Guid tenantId, Guid roleId, string currency, DateOnly effectiveFrom, decimal hourlyCost, DateTimeOffset now)
    {
        if (currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException("The currency must be three uppercase letters.", nameof(currency));
        }

        EnsureInRange(hourlyCost);
        return new ProjectRoleCost
        {
            TenantId = tenantId,
            RoleId = roleId,
            Currency = currency,
            EffectiveFrom = effectiveFrom,
            HourlyCost = hourlyCost,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>Cambia la cifra de esta fecha. <c>false</c>, sin tocar nada, si ya valía lo mismo.</summary>
    public bool Replace(decimal hourlyCost, DateTimeOffset now)
    {
        EnsureInRange(hourlyCost);
        if (HourlyCost == hourlyCost)
        {
            return false;
        }

        HourlyCost = hourlyCost;
        UpdatedAt = now;
        return true;
    }

    private static void EnsureInRange(decimal hourlyCost)
    {
        if (hourlyCost is < 0m or > MaxHourlyCost)
        {
            throw new ArgumentOutOfRangeException(nameof(hourlyCost), "The hourly cost is out of range.");
        }
    }
}
