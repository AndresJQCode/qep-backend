namespace Modules.Tenancy.Domain;

/// <summary>
/// Spec 2026-12-10 §2.4: una cuenta de la empresa en el registro de la baja ante los proveedores. <paramref name="Provider"/> es la
/// clave del catálogo (<c>whatsapp-cloud</c>, <c>instagram</c>, <c>shopify</c>); <paramref name="Account"/>, la WABA, el
/// <c>igUserId</c> o el dominio de la tienda, nunca un token; <paramref name="Outcome"/>, el nombre del resultado (<c>Done</c>,
/// <c>Failed</c>, <c>KeptShared</c>, <c>AlreadyGone</c>); <paramref name="Reason"/>, un código corto fijo, null si salió bien.
/// </summary>
public sealed record TenantDeletionProviderEntry(string Provider, string Account, string Outcome, string? Reason);
