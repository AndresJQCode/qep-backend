namespace Modules.Quotations.Domain;

/// <summary>Los códigos de la clave externa de una cotización: la del borrador que crea una integración sin sesión (spec
/// 2026-10-29 §8.3) y la de la copia al duplicar una cotización de proyecto (spec 794).</summary>
public static class ExternalQuotationErrors
{
    /// <summary>Lo lanza <c>QuotationsUnitOfWork</c> al chocar con <c>IX_quotations_tenant_external_key</c>. No llega a HTTP:
    /// <c>KeyedQuotationCommit</c> lo atrapa y quien lo usa devuelve la cotización que ya existe.</summary>
    public const string ExternalKeyTaken = "quotation.quotation.external_key_taken";
}
