namespace Modules.Quotations.Application;

/// <summary>Una línea de un cobro de proyecto para calcular sus retenciones: la base antes de IVA y si es un servicio o un bien.</summary>
public sealed record ExternalProjectInvoicingLine(decimal Base, bool IsService);

/// <summary>Lo que se sabe de un cobro de proyecto al pedir su parte facturada y sus retenciones. <paramref name="QuotationId"/> es nulo en un
/// proyecto en blanco; <paramref name="CompanyId"/> es la empresa que factura; <paramref name="Today"/>, el día de la empresa (su año da la
/// UVT); <paramref name="Total"/>, lo que suma el cobro con IVA (decide el tope del consumidor final).</summary>
public sealed record ExternalProjectInvoicingRequest(
    Guid TenantId,
    Guid CustomerId,
    Guid? QuotationId,
    Guid? CompanyId,
    string Currency,
    DateOnly Today,
    IReadOnlyList<ExternalProjectInvoicingLine> Lines,
    decimal Total);

/// <summary>A quién se le factura, los códigos de lo que le falta (los mismos de la facturación de un pedido) y las retenciones que aplican
/// sobre las líneas. Lleva datos del cliente: el <c>ToString</c> no los escribe.</summary>
public sealed record ExternalProjectInvoicing(
    ExternalInvoicingParty BilledParty,
    IReadOnlyList<string> Missing,
    IReadOnlyList<ExternalInvoicingWithholding> Withholdings)
{
    public override string ToString() => "ExternalProjectInvoicing { }";
}

/// <summary>
/// Lo que un facturador externo necesita de Cotizaciones para un cobro de proyecto (spec 2026-12-23, tarjeta 676). Lo implementa
/// <see cref="ExternalProjectInvoicingService"/>; el adaptador vive en Bootstrapper. No escribe nada.
/// </summary>
public interface IExternalProjectInvoicing
{
    Task<ExternalProjectInvoicing> GetAsync(ExternalProjectInvoicingRequest request, CancellationToken cancellationToken);
}
