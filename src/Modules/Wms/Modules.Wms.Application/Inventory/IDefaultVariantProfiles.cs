namespace Modules.Wms.Application;

/// <summary>Deja guardados los perfiles logísticos por defecto de las variantes que todavía no tienen uno.</summary>
public interface IDefaultVariantProfiles
{
    /// <summary>Los que faltan, cada uno en su scope y su transacción; si otra petición lo creó primero, no es un error. Pide otra conexión:
    /// se llama antes de tomar candados que otras peticiones esperen (tarjeta 991). Quien llama no puede tener sin confirmar una escritura
    /// de perfil o identificador.</summary>
    Task EnsureAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}
