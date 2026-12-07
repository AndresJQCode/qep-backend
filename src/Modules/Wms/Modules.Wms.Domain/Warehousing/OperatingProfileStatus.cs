namespace Modules.Wms.Domain.Warehousing;

/// <summary>Estado de una versión del perfil operativo (spec 2026-12-07). Se persiste por nombre y vive en
/// <c>CK_operating_profile_versions_status</c>: un valor nuevo va al final y al <c>CHECK</c>.</summary>
public enum OperatingProfileStatus
{
    Saved,
    Active,
    Superseded,
}
