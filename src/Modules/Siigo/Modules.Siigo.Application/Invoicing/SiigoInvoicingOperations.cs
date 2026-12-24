using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Siigo.Domain;

namespace Modules.Siigo.Application.Invoicing;

/// <summary>Para qué se prepara la factura.</summary>
public enum SiigoPreparationMode
{
    /// <summary>Se va a emitir: busca y, si no existe, crea el cliente en Siigo, y anota en la bandeja del operador la ciudad del exterior
    /// que no se pudo vincular. Corre dentro del candado del pedido.</summary>
    Issue,

    /// <summary>Se quiere mostrar la factura: no escribe nada en Siigo (ni busca el cliente) y sólo anota en la bandeja del operador la
    /// ciudad del exterior que no se pudo vincular.</summary>
    Preview,

    /// <summary>Sólo consultar (la factura de un cobro de proyecto, tarjeta 676): no escribe en Siigo ni en QEP, tampoco la ciudad del
    /// exterior en la bandeja del operador, que sólo conoce pedidos.</summary>
    ReadOnly,

    /// <summary>Se va a emitir la factura de un cobro de proyecto (tarjeta 677): busca y, si no existe, crea el cliente en Siigo como
    /// <see cref="Issue"/>, pero no anota la ciudad del exterior en la bandeja del operador, que sólo conoce pedidos.</summary>
    IssueProjectCharge,
}

/// <summary>Por qué Siigo no puede preparar el pedido con esa conexión.</summary>
public enum SiigoPreparationRefusal
{
    CurrencyUnsupported,
    NotConfigured,
}

/// <summary>El resultado de preparar la factura de un pedido: las facturas armadas, lo que falta, lo que no cuadra o un rechazo.</summary>
public abstract record SiigoPreparation
{
    private SiigoPreparation()
    {
    }

    public sealed record Ready(IReadOnlyList<SiigoInvoiceDraft> Drafts, long OrderVersion) : SiigoPreparation;

    public sealed record NotReady(IReadOnlyList<SiigoMissing> Missing) : SiigoPreparation;

    public sealed record TotalsMismatch(decimal QepTotal, decimal ComputedTotal) : SiigoPreparation;

    public sealed record Refused(SiigoPreparationRefusal Reason) : SiigoPreparation;
}

/// <summary>Por qué Siigo rechazó la factura.</summary>
public enum SiigoRejectionKind
{
    Data,
    PaymentsTotal,
    ProviderOutage,
    CredentialsRejected,
}

/// <summary>Por qué Siigo no contestó.</summary>
public enum SiigoNoAnswerReason
{
    Timeout,
    Network,
    RateLimited,
    Unavailable,
}

/// <summary>El resultado de crear la factura en Siigo.</summary>
public abstract record SiigoSendResult
{
    private SiigoSendResult()
    {
    }

    /// <summary>Siigo la creó. <paramref name="Cufe"/> sólo viene si ya salió a la DIAN.</summary>
    public sealed record Created(string Id, string Number, decimal Total, string? Cufe) : SiigoSendResult;

    /// <summary><paramref name="Detail"/> son sólo los códigos de error de Siigo, nunca su mensaje (repite valores del cliente), salvo el
    /// total esperado de <c>invalid_total_payments</c>. <paramref name="AdjustedPayload"/> es la petición con el último pago corregido,
    /// sólo si la diferencia es de redondeo; quien llama decide si la usa.</summary>
    public sealed record Rejected(
        SiigoRejectionKind Kind, string Detail, decimal? ExpectedPaymentsTotal, string? AdjustedPayload) : SiigoSendResult
    {
        // La petición ajustada lleva datos del cliente: un record la imprimiría en cualquier log.
        public override string ToString() => $"Rejected {{ Kind = {Kind}, Detail = {Detail}, ExpectedPaymentsTotal = {ExpectedPaymentsTotal} }}";
    }

    /// <summary><paramref name="MayHaveLeft"/> es <c>false</c> sólo cuando la petición seguro no salió de QEP.</summary>
    public sealed record NoAnswer(SiigoNoAnswerReason Reason, bool MayHaveLeft) : SiigoSendResult;
}

/// <summary>El resultado de enviar a la DIAN una factura ya creada.</summary>
public abstract record SiigoStampResult
{
    private SiigoStampResult()
    {
    }

    public sealed record Stamped(string? Cufe) : SiigoStampResult;

    /// <summary><paramref name="ErrorCode"/> es <c>null</c> si Siigo no dio ningún error.</summary>
    public sealed record Rejected(string? ErrorCode, string ErrorDetail) : SiigoStampResult;

    public sealed record NoAnswer : SiigoStampResult;
}

/// <summary>El resultado de leer una factura de Siigo.</summary>
public abstract record SiigoLookupResult
{
    private SiigoLookupResult()
    {
    }

    public sealed record Found(bool Annulled, bool AcceptedByTaxAuthority) : SiigoLookupResult;

    public sealed record Deleted : SiigoLookupResult;

    public sealed record Unrecognized(int? Status) : SiigoLookupResult;
}

/// <summary>
/// Spec 2026-12-15 §2: lo que Siigo hace por Facturación electrónica cuando es su proveedor. Es lo que antes vivía dentro de
/// <c>IssueSiigoInvoiceHandler</c>, <c>StampSiigoInvoiceHandler</c> y <c>ConfirmSiigoAnnulmentHandler</c> y es de Siigo: cargar la foto del
/// pedido y la configuración de la conexión, armar con <see cref="SiigoInvoiceBuilder"/>, el cliente, <c>POST /v1/invoices</c> con su
/// clasificación de errores, el envío a la DIAN, la lectura de la factura y su PDF. No sabe nada de filas, candados ni tandas: devuelve
/// records de Siigo y el adaptador de Bootstrapper (<c>SiigoInvoicingProvider</c>) los traduce al puerto de Facturación electrónica.
/// <para><b>Emitir</b> (preparar para emitir, mandar, reenviar) exige una conexión <c>Active</c>; <b>consultar lo ya emitido</b> (envío a la
/// DIAN, lectura, PDF) admite también una <c>Paused</c>. La que no se puede usar (clave rechazada, ilegible, o pausada para emitir) es 409
/// <c>siigo.connection_unavailable</c> y se resuelve <b>antes</b> de llamar a Siigo.</para>
/// </summary>
public sealed class SiigoInvoicingOperations(
    ISiigoOrderSource orders,
    ISiigoSettingsRepository settingsRepository,
    ISiigoConnectionDirectory connections,
    ISiigoApi api,
    ISiigoForeignCityInbox foreignCities,
    ILogger<SiigoInvoicingOperations> logger)
{
    private const string SupportedCurrency = "COP";
    private const string AcceptedStampStatus = "Accepted";

    /// <summary>
    /// El pedido (con las mismas precondiciones de la marca manual) y la configuración de <paramref name="connectionId"/>: moneda distinta
    /// de COP o conexión sin configuración son un rechazo, no una excepción. Arma con <see cref="SiigoInvoiceBuilder"/> y, en
    /// <see cref="SiigoPreparationMode.Issue"/> y con todo listo, deja el cliente creado en Siigo (después de armar, porque crear un cliente
    /// no se deshace).
    /// </summary>
    public async Task<SiigoPreparation> PrepareAsync(
        Guid tenantId,
        Guid connectionId,
        Guid orderId,
        IReadOnlyList<SiigoPaymentOverride> payments,
        SiigoPreparationMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payments);
        var input = await orders.GetAsync(tenantId, orderId, cancellationToken)
            ?? throw new ResourceNotFoundException("order.order.not_found", $"Order '{orderId}' was not found.");
        return await PrepareAsync(tenantId, connectionId, input, payments, mode, cancellationToken);
    }

    /// <summary>La factura de un cobro de proyecto. Con <see cref="SiigoPreparationMode.ReadOnly"/> sólo se arma para mostrarla: ni llama a
    /// Siigo ni escribe, y no mira las credenciales, para mostrar el armado aunque la conexión esté pausada. Con
    /// <see cref="SiigoPreparationMode.IssueProjectCharge"/> además deja el cliente creado. El cobro llega ya leído (tarjeta 731).</summary>
    public Task<SiigoPreparation> PrepareProjectChargeAsync(
        Guid tenantId, Guid connectionId, SiigoInvoiceInput input, SiigoPreparationMode mode, CancellationToken cancellationToken) =>
        PrepareAsync(tenantId, connectionId, input, [], mode, cancellationToken);

    /// <summary>La misma preparación con el pedido ya leído, para quien lo tiene en la mano (la vista previa).</summary>
    public async Task<SiigoPreparation> PrepareAsync(
        Guid tenantId,
        Guid connectionId,
        SiigoInvoiceInput input,
        IReadOnlyList<SiigoPaymentOverride> payments,
        SiigoPreparationMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(payments);
        var (settings, refusal) = await LoadSettingsAsync(
            tenantId, connectionId, input.Currency, [.. input.Lines.Select(line => line.VariantId).Distinct()], cancellationToken);
        if (settings is null)
        {
            return new SiigoPreparation.Refused(
                refusal ?? throw new InvalidOperationException("Settings that do not load always carry their reason."));
        }

        // Spec 2026-11-26: la ciudad del exterior sin vincular va a la bandeja del operador antes de armar (el armador la reporta como
        // customer_city_unlinked y el pedido queda sin listo). La anotan emitir y la vista previa: es idempotente por pedido y una falla no
        // tumba nada.
        if (mode is SiigoPreparationMode.Issue or SiigoPreparationMode.Preview)
        {
            await SiigoForeignCityAnnotation.AnnotateAsync(foreignCities, logger, tenantId, input, cancellationToken);
        }

        switch (SiigoInvoiceBuilder.Build(input, settings, payments))
        {
            case SiigoBuildResult.Ready ready:
                if (mode is SiigoPreparationMode.Issue or SiigoPreparationMode.IssueProjectCharge)
                {
                    var credentials = await SiigoInvoiceSupport.CredentialsAsync(connections, tenantId, connectionId, cancellationToken);
                    await EnsureCustomerAsync(credentials, input, ready.Drafts[0], cancellationToken);
                }

                return new SiigoPreparation.Ready(ready.Drafts, input.OrderVersion);
            case SiigoBuildResult.NotReady notReady:
                return new SiigoPreparation.NotReady(notReady.Missing);
            case SiigoBuildResult.TotalsMismatch mismatch:
                return new SiigoPreparation.TotalsMismatch(mismatch.QepTotal, mismatch.ComputedTotal);
            default:
                throw new InvalidOperationException("Unknown build result.");
        }
    }

    /// <summary>
    /// Sólo lo que hace que Siigo rechace un pedido en esa moneda con esa conexión (moneda y configuración), sin armar, escribir ni llamar
    /// a Siigo; <c>null</c> si nada lo rechaza. La usan las dos disponibilidades, la vieja y la neutra.
    /// </summary>
    public async Task<SiigoPreparationRefusal?> RefusalForAsync(
        Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken)
    {
        var (_, refusal) = await LoadSettingsAsync(tenantId, connectionId, currency, [], cancellationToken);
        return refusal;
    }

    // La única copia de la moneda que Siigo factura y de la carga de la configuración por conexión: primero la moneda. Hay configuración o
    // hay motivo, nunca los dos.
    private async Task<(SiigoSettings? Settings, SiigoPreparationRefusal? Refusal)> LoadSettingsAsync(
        Guid tenantId, Guid connectionId, string currency, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (!string.Equals(currency, SupportedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return (null, SiigoPreparationRefusal.CurrencyUnsupported);
        }

        var settings = await settingsRepository.FindByConnectionForInvoiceAsync(
            tenantId, connectionId, variantIds, cancellationToken);
        return (settings, settings is null ? SiigoPreparationRefusal.NotConfigured : null);
    }

    // Spec §6.2: el cliente se resuelve antes de la factura, en una llamada aparte, y sólo después de la validación completa y de armar la
    // petición (crear un cliente no se deshace). Existente y activo: la factura va sólo con su identificación y los datos de Siigo mandan.
    // Corre dentro del candado del pedido, a propósito: POST /v1/customers no lleva Idempotency-Key, y el candado es lo único que evita
    // que dos emisiones del mismo pedido creen dos clientes (spec 2026-12-11-siigo-stamp-token-and-lock;
    // TwoConcurrentIssuesCreateTheCustomerOnce).
    private async Task EnsureCustomerAsync(
        SiigoCredentials credentials, SiigoInvoiceInput input, SiigoInvoiceDraft draft, CancellationToken cancellationToken)
    {
        var identification = SiigoCustomerMapper.Identification(input.BilledParty)!;
        if (await api.FindCustomerAsync(credentials, identification, cancellationToken) is not null)
        {
            return;
        }

        await api.CreateCustomerAsync(
            credentials,
            draft.NewCustomer ?? throw new InvalidOperationException("A ready draft always carries its customer."),
            cancellationToken);
    }

    /// <summary>409 <c>siigo.connection_unavailable</c> si la conexión no se puede usar. No llama a Siigo.</summary>
    public async Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        await SiigoInvoiceSupport.CredentialsAsync(connections, tenantId, connectionId, cancellationToken);

    /// <summary>
    /// <c>POST /v1/invoices</c> con los mismos bytes y la misma clave. «No sé si se creó» es un resultado, no una excepción: quien llama lo
    /// guarda. Sin reintentos propios.
    /// </summary>
    public async Task<SiigoSendResult> SendAsync(
        Guid tenantId, Guid connectionId, string payload, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        var credentials = await SiigoInvoiceSupport.CredentialsAsync(connections, tenantId, connectionId, cancellationToken);
        var outcome = await api.CreateInvoiceAsync(credentials, new SiigoInvoiceRequest(payload), idempotencyKey, cancellationToken);
        return outcome switch
        {
            SiigoInvoiceOutcome.Created created => new SiigoSendResult.Created(created.Id, created.Name, created.Total, created.Cufe),
            SiigoInvoiceOutcome.Rejected rejected => new SiigoSendResult.Rejected(
                RejectionKindOf(rejected.Errors),
                SiigoInvoiceSupport.ErrorDetailOf(rejected.Errors),
                rejected.ExpectedPaymentsTotal,
                SiigoPaymentRounding.Adjust(payload, rejected)),
            SiigoInvoiceOutcome.Transient transient => new SiigoSendResult.NoAnswer(
                NoAnswerReasonOf(transient.Reason), SiigoInvoiceSupport.LeftQep(transient.Reason)),
            _ => throw new InvalidOperationException("Unknown invoice outcome."),
        };
    }

    /// <summary>
    /// <c>POST /v1/invoices/{id}/stamp</c>. Aceptada → <see cref="SiigoStampResult.Stamped"/>; rechazada por la DIAN → los errores del
    /// envío o, si no vienen, los de <c>GET …/stamp/errors</c>; un servicio de Siigo caído o sin respuesta → <see cref="SiigoStampResult.NoAnswer"/>
    /// (no es un rechazo de la DIAN: se reintenta). La clave de acceso rechazada es la conexión, no la DIAN: 409.
    /// </summary>
    public async Task<SiigoStampResult> StampAsync(
        Guid tenantId, Guid connectionId, string siigoInvoiceId, CancellationToken cancellationToken)
    {
        var credentials = await SiigoInvoiceSupport.CredentialsForIssuedAsync(connections, tenantId, connectionId, cancellationToken);
        switch (await api.StampInvoiceAsync(credentials, siigoInvoiceId, cancellationToken))
        {
            case SiigoStampOutcome.Stamped stamped:
                return new SiigoStampResult.Stamped(stamped.Cufe);
            case SiigoStampOutcome.Rejected rejected when rejected.Errors.Any(error => error.Code == SiigoApiErrors.CredentialsRejected):
                throw new ResourceConflictException(SiigoErrorCodes.ConnectionUnavailable, "Siigo rejected the credentials of the connection.");
            case SiigoStampOutcome.Rejected rejected when SiigoApiErrors.IsServiceUnavailable(rejected.Errors):
                return new SiigoStampResult.NoAnswer();
            case SiigoStampOutcome.Rejected rejected:
                var errors = rejected.Errors.Count > 0
                    ? rejected.Errors
                    : await api.GetStampErrorsAsync(credentials, siigoInvoiceId, cancellationToken);
                return new SiigoStampResult.Rejected(
                    errors.Count > 0 ? errors[0].Code : null, SiigoInvoiceSupport.ErrorDetailOf(errors));
            default:
                return new SiigoStampResult.NoAnswer();
        }
    }

    /// <summary><c>GET /v1/invoices/{id}</c>: si existe y si está anulada. Falla cerrado: lo que no se entiende es
    /// <see cref="SiigoLookupResult.Unrecognized"/>. Una anulada y aprobada por la DIAN a la vez lo dice (<c>AcceptedByTaxAuthority</c>).</summary>
    public async Task<SiigoLookupResult> LookupAsync(
        Guid tenantId, Guid connectionId, string siigoInvoiceId, CancellationToken cancellationToken)
    {
        var credentials = await SiigoInvoiceSupport.CredentialsForIssuedAsync(connections, tenantId, connectionId, cancellationToken);
        return await api.GetInvoiceAsync(credentials, siigoInvoiceId, cancellationToken) switch
        {
            SiigoInvoiceLookup.Found found => new SiigoLookupResult.Found(
                found.Annulled, string.Equals(found.StampStatus, AcceptedStampStatus, StringComparison.OrdinalIgnoreCase)),
            SiigoInvoiceLookup.NotFound => new SiigoLookupResult.Deleted(),
            SiigoInvoiceLookup.Unrecognized unrecognized => new SiigoLookupResult.Unrecognized(unrecognized.Status),
            _ => throw new InvalidOperationException("Unknown invoice lookup."),
        };
    }

    /// <summary><c>GET /v1/invoices/{id}/pdf</c>: el PDF ya decodificado. Nunca se guarda.</summary>
    public async Task<byte[]> GetPdfAsync(Guid tenantId, Guid connectionId, string siigoInvoiceId, CancellationToken cancellationToken)
    {
        var credentials = await SiigoInvoiceSupport.CredentialsForIssuedAsync(connections, tenantId, connectionId, cancellationToken);
        return await api.GetInvoicePdfAsync(credentials, siigoInvoiceId, cancellationToken);
    }

    // El mismo orden de precedencia de siempre: los pagos que no suman, después una caída de servicio y después las credenciales.
    private static SiigoRejectionKind RejectionKindOf(IReadOnlyList<SiigoError> errors)
    {
        if (errors.Any(error => string.Equals(error.Code, SiigoApiErrors.InvalidTotalPayments, StringComparison.OrdinalIgnoreCase)))
        {
            return SiigoRejectionKind.PaymentsTotal;
        }

        if (SiigoApiErrors.IsServiceUnavailable(errors))
        {
            return SiigoRejectionKind.ProviderOutage;
        }

        return errors.Any(error => string.Equals(error.Code, SiigoApiErrors.CredentialsRejected, StringComparison.Ordinal))
            ? SiigoRejectionKind.CredentialsRejected
            : SiigoRejectionKind.Data;
    }

    // Lo que el tenant no puede corregir (Partner-Id o token que faltan) cae en Unavailable: quien lo arregla lo ve en Grafana.
    private static SiigoNoAnswerReason NoAnswerReasonOf(string reason) => reason switch
    {
        "timeout" => SiigoNoAnswerReason.Timeout,
        "network" => SiigoNoAnswerReason.Network,
        "http_429" => SiigoNoAnswerReason.RateLimited,
        _ => SiigoNoAnswerReason.Unavailable,
    };
}
