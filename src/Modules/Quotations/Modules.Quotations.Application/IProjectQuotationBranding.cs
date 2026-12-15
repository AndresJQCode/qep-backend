namespace Modules.Quotations.Application;

/// <summary>
/// El logo público de la empresa para la página del cliente (spec 2026-12-15 de envío, D-7): la URL pública del logo que Storage
/// publicó, o <c>null</c> si la empresa no tiene logo, no está publicado o es de otra empresa. Adaptador en Bootstrapper sobre Tenancy y
/// Storage.
/// </summary>
public interface IProjectQuotationBranding
{
    Task<string?> LogoUrlAsync(Guid tenantId, CancellationToken cancellationToken);
}
