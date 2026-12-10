namespace Modules.Tenancy.Domain;

/// <summary><see cref="Running"/> y <see cref="Failed"/> son una eliminación abierta: la empresa no se puede cambiar.
/// <see cref="Completed"/> sólo queda como registro, porque la empresa ya no existe.</summary>
public enum TenantDeletionStatus
{
    Running,
    Failed,
    Completed,
}
