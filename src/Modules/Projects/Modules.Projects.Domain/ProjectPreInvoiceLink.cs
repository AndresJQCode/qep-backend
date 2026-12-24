namespace Modules.Projects.Domain;

/// <summary>En qué está el enlace de un envío (tarjeta 662). <see cref="Replaced"/>: su envío ya no es el último de ninguna prefactura del cobro,
/// y se responde como si no existiera. <see cref="Open"/>: se puede responder. <see cref="Answered"/>: el cliente ya respondió por él y la
/// prefactura sigue siendo la última, así que se lee. <see cref="Closed"/>: el equipo la cerró o ya hay algo más nuevo.</summary>
public enum ProjectPreInvoiceLinkState
{
    Replaced,
    Open,
    Answered,
    Closed,
}

/// <summary>
/// Enlace de la prefactura (<c>ProjectPreInvoiceLink</c>, spec 2026-12-23, tarjeta 659): la dirección secreta del correo con que el cliente la
/// responde. Sólo guarda el SHA-256 del token de un envío, con el mismo id del envío. Sin estado propio: que esté abierto o cerrado lo dice el
/// cobro (<see cref="ProjectCharge.IsPreInvoiceLinkOpen"/>), así reenviar, responder, anular y facturar lo cierran sin tocar su fila.
/// </summary>
public sealed class ProjectPreInvoiceLink
{
    // EF Core materializa por acá; Issue es la única entrada para el código.
    private ProjectPreInvoiceLink()
    {
        TokenHash = [];
    }

    /// <summary>El <see cref="ProjectPreInvoice.SendId"/> del envío que lo emitió.</summary>
    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid PreInvoiceId { get; private set; }

    /// <summary>SHA-256 del token (<c>PublicLinkTokens.HashOf</c> de BuildingBlocks.Application): el token nunca se guarda.</summary>
    public byte[] TokenHash { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static ProjectPreInvoiceLink Issue(Guid sendId, Guid tenantId, Guid preInvoiceId, byte[] tokenHash, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tokenHash);
        if (sendId == Guid.Empty || tenantId == Guid.Empty || preInvoiceId == Guid.Empty)
        {
            throw new ArgumentException("A pre-invoice link needs its send, tenant and pre-invoice.");
        }

        if (tokenHash.Length == 0)
        {
            throw new ArgumentException("A pre-invoice link needs the hash of its token.", nameof(tokenHash));
        }

        return new ProjectPreInvoiceLink
        {
            Id = sendId,
            TenantId = tenantId,
            PreInvoiceId = preInvoiceId,
            TokenHash = tokenHash,
            CreatedAt = now,
        };
    }
}
