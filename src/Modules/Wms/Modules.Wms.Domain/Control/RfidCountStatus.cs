namespace Modules.Wms.Domain.Control;

/// <summary>Lo que un conteo por RFID dice de un producto. Los nombres viajan por la API y viven en
/// <c>CK_rfid_count_lines_status</c>: no se renombran.</summary>
public enum RfidCountStatus
{
    Matches,
    Differs,
    Untagged,
    Unexpected,
    SerialTracked,
}
