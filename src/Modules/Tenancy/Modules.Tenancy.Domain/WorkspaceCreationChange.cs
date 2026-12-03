namespace Modules.Tenancy.Domain;

/// <summary>
/// Las reglas del cambio del interruptor de creación de workspaces (spec 2026-12-02 § 4.3). Los motivos por dirección son los de
/// un módulo y los de un proveedor: misma consola y mismo criterio comercial.
/// </summary>
public static class WorkspaceCreationChange
{
    public const string NoChangesCode = "tenancy.workspace_creation.no_changes";
    public const string ReasonNotAllowedCode = "tenancy.workspace_creation.reason_not_allowed";

    /// <summary>El motivo antes que el «sin cambios», en el mismo orden que los módulos y los proveedores.</summary>
    public static void EnsureAllowed(TenantModuleStatus from, TenantModuleStatus to, ChangeReason reason)
    {
        var allowed = to == TenantModuleStatus.Active
            ? TenantChangeVocabulary.ModuleActivationReasons
            : TenantChangeVocabulary.ModuleDeactivationReasons;
        if (!allowed.Contains(reason))
        {
            throw new TenantDomainException(
                ReasonNotAllowedCode,
                $"'{TenantChangeVocabulary.ToText(reason)}' is not a reason to {(to == TenantModuleStatus.Active ? "enable" : "disable")} workspace creation.");
        }

        if (from == to)
        {
            throw new TenantDomainException(
                NoChangesCode, $"Workspace creation is already {TenantChangeVocabulary.ToText(to)}.");
        }
    }
}
