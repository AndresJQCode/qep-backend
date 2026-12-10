namespace BuildingBlocks.Application;

/// <summary>
/// Cómo un módulo le avisa a cada proveedor externo (Meta, Shopify…) que QEP deja de atender las cuentas de una empresa que se
/// está eliminando (spec 2026-12-10). Vive en BuildingBlocks, con la misma forma que <see cref="ITenantDataPurger"/> e
/// <see cref="IUserReferencePurger"/>, para que Tenancy resuelva <c>IEnumerable&lt;ITenantProviderOffboarding&gt;</c> sin
/// referenciar a Integrations.
/// </summary>
/// <remarks>
/// El procesador de la eliminación la corre una sola vez, antes de los purgadores (las credenciales todavía existen), y guarda el
/// resultado en el registro de la eliminación antes de purgar: un reintento no vuelve a llamar a los proveedores.
/// </remarks>
public interface ITenantProviderOffboarding
{
    /// <summary>Módulo que da de baja (hoy sólo <c>integrations</c>).</summary>
    string Source { get; }

    /// <summary>
    /// Da de baja ante cada proveedor las cuentas de la empresa que ninguna otra usa. Lo que pase en la llamada a un proveedor NO
    /// lanza: un fallo del proveedor vuelve como <see cref="ProviderOffboardingOutcome.Failed"/> con su motivo, y una excepción
    /// inesperada de la llamada (incluido un bug del cliente del proveedor) vuelve como Failed con <c>unexpected_error</c>. Sólo
    /// suben, y cuentan como intento fallido de la eliminación, lo que lanza la base (las consultas de las cuentas, fuera de cada
    /// llamada) y la cancelación de <paramref name="cancellationToken"/> (el apagado del host).
    /// </summary>
    Task<IReadOnlyList<ProviderOffboardingResult>> OffboardAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// Lo que pasó con una cuenta. <paramref name="Provider"/>: clave del catálogo (<c>whatsapp-cloud</c>, <c>instagram</c>,
/// <c>shopify</c>). <paramref name="Account"/>: WABA, <c>igUserId</c> o dominio de la tienda; nunca un token.
/// <paramref name="Reason"/>: código corto fijo, nunca el mensaje del proveedor; null si <see cref="ProviderOffboardingOutcome.Done"/>.
/// </summary>
public sealed record ProviderOffboardingResult(string Provider, string Account, ProviderOffboardingOutcome Outcome, string? Reason);

public enum ProviderOffboardingOutcome
{
    /// <summary>El proveedor aceptó la baja.</summary>
    Done,

    /// <summary>No se pudo dar de baja; el motivo va en <see cref="ProviderOffboardingResult.Reason"/>.</summary>
    Failed,

    /// <summary>Otra empresa también usa la cuenta: no se llamó.</summary>
    KeptShared,

    /// <summary>El proveedor ya la había soltado (la app ya no está instalada): no se llamó.</summary>
    AlreadyGone,
}
