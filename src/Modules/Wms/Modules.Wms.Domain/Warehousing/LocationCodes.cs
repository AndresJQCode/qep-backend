namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Códigos de las ubicaciones que nacen con la bodega y la regla de formato de P-4. El código se imprime en una etiqueta
/// Code 128 y la app lo busca por igualdad exacta, así que se normaliza una sola vez, aquí.
/// </summary>
/// <remarks>
/// Los valores van en español (spec 2026-12-04, semilla inicial, D-3) y aplican a toda bodega creada desde entonces; sin tildes
/// ni <c>Ñ</c>, porque el formato no las admite. Las bodegas anteriores se borraron con <c>DeleteExistingWarehouses</c>, así que
/// no conviven códigos viejos. Ninguna lógica depende de este texto: las virtuales se buscan por rol y la zona, el muelle,
/// <c>GENERAL</c> y la mano del operario por id.
/// </remarks>
public static class LocationCodes
{
    public const string Supplier = "PROVEEDOR";
    public const string Customer = "CLIENTE";
    public const string Adjustment = "AJUSTE";
    public const string Transit = "TRANSITO";
    public const string ReceivingZone = "RECEPCION";
    public const string ReceivingDock = "REC-01";

    /// <summary>La ubicación donde cae el stock del inventario básico (bodega principal).</summary>
    public const string General = "GENERAL";

    /// <summary>La mano o el carro del operario en una tarea de dos pasos (T6). Si el usuario ya usó el código, se toma
    /// <c>EN-MANO-1</c>, <c>EN-MANO-2</c>…: la bodega la reconoce por id, no por este texto.</summary>
    public const string Handling = "EN-MANO";

    /// <summary>Prefijo del código que el backend le pone al bin de empaque de una mesa de trabajo nueva cuando no le escriben uno
    /// (<c>MESA-01</c>, <c>MESA-02</c>…, spec 2026-12-07).</summary>
    public const string StationPrefix = "MESA";

    public const int MaxLength = 32;

    /// <summary><c>Trim</c> + mayúsculas, y solo <c>[A-Z0-9._-]{1,32}</c>. <paramref name="invalidCode"/> es el código de error del
    /// llamador (bodega o ubicación): la regla es la misma, el 422 cambia.</summary>
    public static string Normalize(string code, string invalidCode)
    {
        ArgumentNullException.ThrowIfNull(invalidCode);

        var normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length is 0 or > MaxLength || !normalized.All(IsAllowed))
        {
            throw new WmsDomainException(invalidCode, "The code must have 1 to 32 characters among A-Z, 0-9, '.', '_' and '-'.");
        }

        return normalized;
    }

    /// <summary>Los roles que solo existen como ubicación virtual: la API no los deja crear.</summary>
    public static bool IsVirtualRole(LocationRole role) =>
        role is LocationRole.Supplier or LocationRole.Customer or LocationRole.Adjustment or LocationRole.Transit;

    /// <summary>Los roles que sólo pone el sistema: los virtuales y <c>Handling</c> (física, pero una por bodega y creada con
    /// ella). La API responde <c>wms.location.role_not_allowed</c> si alguien los pide.</summary>
    public static bool IsSystemRole(LocationRole role) => IsVirtualRole(role) || role == LocationRole.Handling;

    private static bool IsAllowed(char c) =>
        c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-';
}
