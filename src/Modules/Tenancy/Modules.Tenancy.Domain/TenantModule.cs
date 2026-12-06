namespace Modules.Tenancy.Domain;

/// <summary>
/// Un módulo de un tenant y su estado (spec 2026-10-08 §3): la fila es el entitlement y su
/// <see cref="Status"/> dice si está contratado. Desactivar ya no es borrar: la fila queda con su estado
/// y el historial (<see cref="TenantChange"/>) guarda quién, cuándo y por qué. <see cref="EnabledAt"/> es
/// cuándo se creó la fila por primera vez; <see cref="StatusChangedAt"/>, el último cambio de estado.
/// <see cref="Source"/> no se valida acá: el código sólo escribe <see cref="TenantModuleSources"/>,
/// <c>backfill</c> y <c>manual</c> sólo los escribe SQL, y el <c>CHECK</c> de la tabla es la única
/// validación.
/// </summary>
public sealed class TenantModule
{
    public const int SourceMaxLength = 16;
    public const int NoteMaxLength = 300;
    public const int StatusMaxLength = 16;

    private TenantModule()
    {
        ModuleKey = null!;
        Source = string.Empty;
    }

    private TenantModule(
        TenantId tenantId, TenantModuleKey moduleKey, string source, DateTimeOffset enabledAt, string? note)
    {
        TenantId = tenantId;
        ModuleKey = moduleKey;
        Source = source;
        EnabledAt = enabledAt;
        Note = note;
        Status = TenantModuleStatus.Active;
        StatusChangedAt = enabledAt;
    }

    public TenantId TenantId { get; private set; }

    public TenantModuleKey ModuleKey { get; private set; }

    public DateTimeOffset EnabledAt { get; private set; }

    public string Source { get; private set; }

    public string? Note { get; private set; }

    public TenantModuleStatus Status { get; private set; }

    public DateTimeOffset StatusChangedAt { get; private set; }

    /// <summary>Spec 2026-12-05: el 422 cuando el módulo no admite esconderse del menú.</summary>
    public const string MenuHidingNotSupportedCode = "tenancy.modules.menu_hiding_not_supported";

    /// <summary>Spec 2026-12-05: el 422 cuando se intenta esconder un módulo sin fila activa.</summary>
    public const string MenuHidingRequiresActiveCode = "tenancy.modules.menu_hiding_requires_active";

    // Una sola lista: admitir otro módulo es una línea. Hoy sólo catalog, que no se puede apagar porque purchases depende de él.
    private static readonly TenantModuleKey[] MenuHideableKeys = [TenantModuleKeys.Catalog];

    /// <summary>Spec 2026-12-05: si la entrada de este módulo puede esconderse del menú del tenant.</summary>
    public static bool SupportsMenuHiding(TenantModuleKey key) => MenuHideableKeys.Contains(key);

    /// <summary>Spec 2026-12-05: sólo la presentación del menú; no cambia permisos ni el estado efectivo del módulo.</summary>
    public bool HiddenInMenu { get; private set; }

    public static TenantModule Create(
        TenantId tenantId, TenantModuleKey moduleKey, string source, DateTimeOffset enabledAt, string? note) =>
        new(tenantId, moduleKey, source, enabledAt, note);

    public void Activate(DateTimeOffset occurredAt) => ChangeTo(TenantModuleStatus.Active, occurredAt);

    public void Deactivate(DateTimeOffset occurredAt) => ChangeTo(TenantModuleStatus.Inactive, occurredAt);

    /// <summary>Devuelve si cambió. Esconder exige la fila activa; mostrar nunca lanza.</summary>
    public bool ChangeMenuVisibility(bool hidden)
    {
        if (hidden && Status != TenantModuleStatus.Active)
        {
            throw new TenantDomainException(
                MenuHidingRequiresActiveCode,
                $"The '{ModuleKey.Value}' module must be active to hide it from the menu.");
        }

        if (HiddenInMenu == hidden)
        {
            return false;
        }

        HiddenInMenu = hidden;
        return true;
    }

    // Sin cambios vacíos (§3): el lote ya lo filtra, pero el agregado no confía en quien lo llama.
    private void ChangeTo(TenantModuleStatus next, DateTimeOffset occurredAt)
    {
        if (Status == next)
        {
            throw new TenantDomainException(
                TenantModuleChangeBatch.NoChangesCode,
                $"The '{ModuleKey.Value}' module is already {TenantChangeVocabulary.ToText(next)}.");
        }

        Status = next;
        StatusChangedAt = occurredAt;
    }
}

/// <summary>Los orígenes que escribe el código. <c>backfill</c> y <c>manual</c> los escribe SQL.</summary>
public static class TenantModuleSources
{
    public const string Signup = "signup";
    public const string Seed = "seed";

    /// <summary>Spec 2026-10-08 §3: la fila la creó la consola (el módulo nunca había existido).</summary>
    public const string Operator = "operator";

    /// <summary>Spec 2026-11-17: la fila la creó la aceptación de una invitación de mayorista.</summary>
    public const string Invitation = "invitation";
}
