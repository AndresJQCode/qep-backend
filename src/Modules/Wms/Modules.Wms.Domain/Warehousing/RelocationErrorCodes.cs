namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Los códigos de la reubicación de placas (spec 2026-12-07 §5). Viven en su propia clase y no en <c>WmsErrorCodes</c> para no
/// chocar con la rama de diagnóstico y simulación, que se trabaja en paralelo (§3.8). Son contrato: no se renombran.
/// </summary>
public static class RelocationErrorCodes
{
    public const string NoLayout = "wms.relocation.no_layout";
    public const string NoActiveProfile = "wms.relocation.no_active_profile";
    public const string ProposalNotFound = "wms.relocation.proposal_not_found";
    public const string ProposalStale = "wms.relocation.proposal_stale";
    public const string AlreadyResolved = "wms.relocation.already_resolved";

    /// <summary>El <c>rejection</c> de un movimiento: las reglas que siempre se cumplen (§5.2). No son errores HTTP.</summary>
    public static class Rejection
    {
        public const string HandlingUnitHasOpenTask = "handling_unit_has_open_task";
        public const string DestinationBlocked = "destination_blocked";
        public const string StorageClassMismatch = "storage_class_mismatch";
        public const string DestinationFull = "destination_full";
    }
}
