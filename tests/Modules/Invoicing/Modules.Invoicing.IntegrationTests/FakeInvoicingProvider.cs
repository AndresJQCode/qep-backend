using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-2: el segundo proveedor de facturación, que sólo existe en las pruebas. Es el borde que se simula: conexiones propias, respuestas que
/// cada prueba programa y lo que le mandaron. Sus plazos (1 h, 2 min, 3 min) no son los de ningún proveedor real, para que la prueba vea
/// que la factura usa los de quien la mandó.
/// </summary>
internal sealed class FakeInvoicingProvider : IInvoicingProvider
{
    public const string ProviderKey = "fake";

    public static readonly byte[] PdfBytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x66, 0x61, 0x6B, 0x65];

    private readonly List<InvoiceSendRequest> _sent = [];
    private readonly List<InvoiceProviderRef> _consulted = [];

    public string Key => ProviderKey;

    public string Name => "Proveedor de pruebas";

    public InvoiceTimings Timings { get; } = new(TimeSpan.FromHours(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3));

    private Guid? _connectionId;

    /// <summary>La conexión de Integraciones que enlazó el harness. El puerto exige que cada conexión listada exista en
    /// <c>integrations.connections</c> (la asignación y el borrado se apoyan en eso): inventar el id daría un proveedor que el sistema no
    /// admite. Sin enlazar, lanza, para que olvidarlo no salga como un 422.</summary>
    public Guid ConnectionId => _connectionId ?? throw new InvalidOperationException("The test provider has no linked connection.");

    public void Link(Guid connectionId) => _connectionId = connectionId;

    /// <summary>Lo que contesta cada envío; de fábrica, creada.</summary>
    public Func<InvoiceSendRequest, InvoiceSendResult> Answer { get; set; } = Created;

    /// <summary>La negativa del proveedor a facturar con la conexión; de fábrica, ninguna.</summary>
    public InvoicePreparationRefusal? Refusal { get; set; }

    public IReadOnlyList<InvoiceSendRequest> Sent => _sent;

    /// <summary>Las facturas ya creadas por las que le preguntaron: enviar a la DIAN, consultar y pedir el PDF.</summary>
    public IReadOnlyList<InvoiceProviderRef> Consulted => _consulted;

    public static InvoiceSendResult Created(InvoiceSendRequest request) =>
        new InvoiceSendResult.Created("fake-invoice-1", "FAKE-1", 35_700m, TaxAuthorityId: null);

    public Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InvoicingConnectionRef>>([new(ConnectionId, "Cuenta de pruebas")]);

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>(
            connectionIds.ToDictionary(id => id, _ => (IReadOnlyList<string>)[]));

    public Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<InvoicePreparationRefusal?> RefusalForAsync(
        Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken) => Task.FromResult(Refusal);

    public Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<InvoicePreparation>(new InvoicePreparation.Ready(
            [new PreparedInvoice(InvoiceKind.Order, $$"""{"order":"{{request.OrderId}}"}""", 35_700m,
                [new PreparedPayment(null, "fake-cash", 35_700m, new DateOnly(2026, 12, 15))])], OrderVersion: 1));

    public Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken cancellationToken)
    {
        _sent.Add(request);
        return Task.FromResult(Answer(request));
    }

    public Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        _consulted.Add(invoice);
        return Task.FromResult<InvoiceStampResult>(new InvoiceStampResult.Stamped("fake-tax-id"));
    }

    public Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        _consulted.Add(invoice);
        return Task.FromResult<InvoiceLookupResult>(
            new InvoiceLookupResult.Found(Annulled: true, AcceptedByTaxAuthority: false, []));
    }

    public Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        _consulted.Add(invoice);
        return Task.FromResult(new InvoicePdf(PdfBytes));
    }
}
