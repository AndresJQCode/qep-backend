namespace Modules.Projects.Domain;

/// <summary>
/// Rol (<c>ProjectRole</c>): perfil que trabaja en un proyecto, con una tarifa por hora por moneda (spec 2026-12-22, tarjeta 713). No se borra:
/// las horas de las plantillas de alcance, y desde la rebanada 2 las de las cotizaciones, lo nombran; se archiva. La lista del
/// tenant se reemplaza entera por <see cref="ProjectRoleCatalog.Replace"/>, que fija también la <see cref="Position"/>.
/// <para><b>Dónde vive cada tarifa:</b> <see cref="HourlyRate"/> es la <b>tarifa base</b> y <see cref="Currency"/> su moneda; <see cref="OtherRates"/>
/// guarda las demás monedas y nunca repite la base. Se partió así y no en una tabla aparte porque durante un despliegue el pod viejo sigue
/// escribiendo <c>hourly_rate</c>: de este modo no queda una copia vieja en otro sitio. <see cref="Currency"/> <c>null</c> es un rol que escribió ese pod
/// viejo: su base se lee en la moneda de la empresa (<c>tenantCurrency</c>), que es la única que hoy resuelve el <c>null</c>.</para>
/// <para><b>Riesgo del despliegue:</b> un pod viejo que edita un rol cuya base es USD escribe su cifra (pensada en la moneda de la empresa) sobre <c>hourly_rate</c>
/// y queda marcada como USD: la pantalla que manda <c>rates</c> se publica cuando no queden pods viejos.</para>
/// </summary>
public sealed class ProjectRole
{
    public const int NameMaxLength = 80;

    // Tope de la tarifa: cabe en numeric(14,2) con holgura y es lo que el validador deja pasar.
    public const decimal MaxHourlyRate = 999_999_999_999.99m;

    private ProjectRole()
    {
        Name = string.Empty;
        OtherRates = new Dictionary<string, decimal>(StringComparer.Ordinal);
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    /// <summary>La tarifa base, en <see cref="Currency"/> (o en la moneda de la empresa si ésta es <c>null</c>).</summary>
    public decimal HourlyRate { get; private set; }

    /// <summary>La moneda de <see cref="HourlyRate"/>. <c>null</c> sólo en un rol que escribió el binario viejo; <see cref="Place"/> siempre la escribe.</summary>
    public string? Currency { get; private set; }

    /// <summary>Las tarifas en las demás monedas, por código. Nunca incluye la moneda base.</summary>
    public IReadOnlyDictionary<string, decimal> OtherRates { get; private set; }

    public bool IsArchived { get; private set; }

    /// <summary>Lugar en la lista del tenant, desde 1. La pantalla repinta la lista en este orden.</summary>
    public int Position { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    public static ProjectRole Create(
        Guid tenantId,
        Guid id,
        string name,
        RoleRates rates,
        string tenantCurrency,
        bool archived,
        int position,
        DateTimeOffset now)
    {
        var role = new ProjectRole { Id = id, TenantId = tenantId, CreatedAt = now };
        role.Place(name, rates, tenantCurrency, archived, position, now);
        return role;
    }

    /// <summary>La tarifa en esa moneda, o <c>null</c> si el rol no la tiene. <paramref name="tenantCurrency"/> sólo resuelve el <c>null</c> de
    /// <see cref="Currency"/>; nunca se convierte ni se toma la tarifa de otra moneda.</summary>
    public decimal? RateIn(string currency, string tenantCurrency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantCurrency);
        if (string.Equals(BaseCurrency(tenantCurrency), currency, StringComparison.OrdinalIgnoreCase))
        {
            return HourlyRate;
        }

        return OtherRates.TryGetValue(currency.ToUpperInvariant(), out var other) ? other : null;
    }

    /// <summary>Todas las tarifas del rol, la base primero.</summary>
    public RoleRates RatesOf(string tenantCurrency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantCurrency);
        var baseCurrency = BaseCurrency(tenantCurrency);
        return RoleRates.Of(
            new[] { (baseCurrency, HourlyRate) }
                .Concat(OtherRates.Where(other => other.Key != baseCurrency).Select(other => (other.Key, other.Value))));
    }

    /// <summary>Renombrar, cambiar las tarifas, archivar y restaurar son la misma operación con otros valores: el <c>PUT</c> reemplaza todo.
    /// La base es la tarifa de la moneda de la empresa si está entre <paramref name="rates"/>; si no, la que ya era la base si sigue; si no, la primera
    /// en el orden recibido. <see cref="Currency"/> queda siempre escrita.</summary>
    public void Place(
        string name, RoleRates rates, string tenantCurrency, bool archived, int position, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantCurrency);
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"A role name has 1 to {NameMaxLength} characters.", nameof(name));
        }

        if (position < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(position), position, "Positions start at 1.");
        }

        // Currency es la base de antes; null en un rol recién creado o escrito por el binario viejo (su base, la de la empresa, ya se buscó).
        var baseRate = rates.Entries.FirstOrDefault(entry => entry.Currency == tenantCurrency)
            ?? rates.Entries.FirstOrDefault(entry => entry.Currency == Currency)
            ?? rates.Entries[0];

        Name = trimmed;
        Currency = baseRate.Currency;
        HourlyRate = baseRate.HourlyRate;
        OtherRates = rates.Entries
            .Where(entry => entry.Currency != baseRate.Currency)
            .ToDictionary(entry => entry.Currency, entry => entry.HourlyRate, StringComparer.Ordinal);
        IsArchived = archived;
        Position = position;
        UpdatedAt = now;
    }

    private string BaseCurrency(string tenantCurrency) => Currency ?? tenantCurrency;
}
