using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

// Spec 2026-12-15 §2, «El puerto IInvoicingProvider»: lo que Invoicing le pide a un proveedor de facturación electrónica y lo que el
// proveedor contesta. Ningún nombre, código ni comentario nombra a un proveedor concreto. Las uniones son cerradas (constructor privado):
// quien las lee cubre todos los casos, y un caso nuevo rompe la compilación de quien no lo cubrió.
//
// Lo que lleva datos del cliente (el cuerpo de la factura) no sale a ningún log: los records que lo guardan escriben un ToString sin él.

/// <summary>Una credencial que el adaptador de un Proveedor de facturación enmascara en lo que guarda de una llamada fallida:
/// <paramref name="Credential"/> es dónde viaja (un header, un campo del cuerpo) y <paramref name="Placeholder"/> lo que queda escrito en su
/// lugar.</summary>
public sealed record InvoicingCredentialMask
{
    public InvoicingCredentialMask(string credential, string placeholder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credential);
        ArgumentException.ThrowIfNullOrWhiteSpace(placeholder);
        Credential = credential;
        Placeholder = placeholder;
    }

    public string Credential { get; }

    public string Placeholder { get; }
}

/// <summary>Lo que un Proveedor de facturación declara de sus llamadas fallidas: las operaciones que guarda (el filtro <c>operation</c> se
/// valida contra ellas) y lo que enmascara. Todo proveedor habla con credenciales: uno que no declara qué enmascara no se puede construir.
/// </summary>
public sealed record InvoicingCallFailureProfile
{
    public InvoicingCallFailureProfile(IReadOnlyList<string> operations, IReadOnlyList<InvoicingCredentialMask> masks)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(masks);
        if (operations.Count == 0)
        {
            throw new ArgumentException("At least one operation is required.", nameof(operations));
        }

        if (masks.Count == 0)
        {
            throw new ArgumentException("At least one credential mask is required.", nameof(masks));
        }

        if (operations.Any(operation =>
                string.IsNullOrWhiteSpace(operation) || operation.Length > InvoicingCallFailure.OperationMaxLength))
        {
            throw new ArgumentException(
                $"An operation is not blank and has at most {InvoicingCallFailure.OperationMaxLength} characters.", nameof(operations));
        }

        Operations = operations;
        Masks = masks;
    }

    public IReadOnlyList<string> Operations { get; }

    public IReadOnlyList<InvoicingCredentialMask> Masks { get; }
}

/// <summary>La forma de pago que quien factura eligió para un comprobante, en la factura de ese tipo.</summary>
public sealed record InvoicePaymentChoice(InvoiceKind Kind, Guid ProofId, string ProviderPaymentTypeId);

/// <summary>Para qué se prepara la factura.</summary>
public enum InvoicePreparationMode
{
    /// <summary>Se va a emitir. Corre <b>dentro</b> del candado del pedido y puede escribir en el proveedor lo que la factura necesita antes
    /// de salir (por ejemplo, el cliente); nunca crea la factura.</summary>
    Issue,

    /// <summary>Se quiere mostrar la factura: no escribe nada en el proveedor; puede dejar en QEP los avisos que el pedido necesita para
    /// quedar listo (idempotentes, y una falla no tumba la respuesta).</summary>
    Preview,
}

/// <summary>Prepara la factura de un pedido con la conexión de la que se va a emitir. <paramref name="Payments"/> vacío usa la propuesta de
/// la cuenta de cobro del pedido.</summary>
public sealed record InvoicePreparationRequest(
    Guid TenantId,
    Guid ConnectionId,
    Guid OrderId,
    IReadOnlyList<InvoicePaymentChoice> Payments,
    InvoicePreparationMode Mode);

/// <summary>Un dato que falta para facturar. <paramref name="Code"/> es contrato con la pantalla, que lo traduce; nunca lleva datos del
/// cliente. <paramref name="Reference"/> y <paramref name="Label"/> dicen a qué se refiere (el paso, la variante, el asesor…).</summary>
public sealed record InvoiceMissing(string Code, string? Reference, string? Label);

/// <summary>Un pago de la factura armada: a qué forma de pago del proveedor va, cuánto y cuándo vence. <c>ProofId</c> es nulo en el saldo sin
/// soporte. No lleva datos del cliente.</summary>
public sealed record PreparedPayment(Guid? ProofId, string ProviderPaymentTypeId, decimal Value, DateOnly DueDate);

/// <summary>Una línea de la factura armada: <paramref name="Base"/> es antes de IVA y <paramref name="TaxAmount"/> el IVA que el proveedor va
/// a calcular de ella.</summary>
public sealed record PreparedInvoiceLine(string Description, decimal Quantity, decimal Base, int TaxPercentage, decimal TaxAmount);

/// <summary>Una retención de la factura armada con el monto que el proveedor va a calcular.</summary>
public sealed record PreparedWithholding(string Name, string Type, decimal Percentage, decimal Amount);

/// <summary>Lo que el cuerpo de la factura armada lleva, para mostrarlo: sale del mismo armado, nunca de otra cuenta. Las observaciones y las
/// líneas pueden llevar datos del cliente: el <c>ToString</c> no los escribe.</summary>
public sealed record PreparedInvoiceDetail(
    IReadOnlyList<PreparedInvoiceLine> Lines, IReadOnlyList<PreparedWithholding> Withholdings, string Observations)
{
    public override string ToString() => "PreparedInvoiceDetail { }";
}

/// <summary>Prepara la factura de un cobro de proyecto con la conexión indicada, para mostrarla o para emitirla según <paramref name="Mode"/>
/// (spec 2026-12-23, tarjetas 676 y 677).</summary>
public sealed record ProjectChargePreparationRequest(
    Guid TenantId, Guid ConnectionId, InvoicingProjectCharge Charge, InvoicePreparationMode Mode);

/// <summary>Una factura armada: su tipo, el cuerpo exacto que el proveedor mandará y lo que suman sus pagos (el neto). El cuerpo es opaco
/// para Invoicing y lleva datos del cliente: se guarda en <c>request_json</c> y nunca sale de la capa de aplicación.</summary>
public sealed record PreparedInvoice(
    InvoiceKind Kind, string Payload, decimal Total, IReadOnlyList<PreparedPayment> Payments, PreparedInvoiceDetail Detail)
{
    public override string ToString() => $"PreparedInvoice {{ Kind = {Kind}, Total = {Total} }}";
}

/// <summary>Por qué el proveedor no puede preparar el pedido con esa conexión.</summary>
public enum InvoicePreparationRefusal
{
    /// <summary>Sólo se factura en pesos colombianos.</summary>
    CurrencyUnsupported,

    /// <summary>La conexión no tiene configuración del proveedor.</summary>
    NotConfigured,
}

/// <summary>El resultado de preparar: lista para enviar, con faltantes, con ítems que no cuadran con el total del pedido, o rechazada.</summary>
public abstract record InvoicePreparation
{
    private InvoicePreparation()
    {
    }

    /// <summary>Las facturas armadas, la del pedido primero, y la versión del pedido con la que se armaron: es la que guarda la fila.</summary>
    public sealed record Ready(IReadOnlyList<PreparedInvoice> Drafts, long OrderVersion) : InvoicePreparation;

    /// <summary>Todo lo que falta, junto: la pantalla lo muestra de una vez.</summary>
    public sealed record NotReady(IReadOnlyList<InvoiceMissing> Missing) : InvoicePreparation;

    /// <summary>Los ítems no cuadran con el total del pedido por más de la tolerancia.</summary>
    public sealed record TotalsMismatch(decimal QepTotal, decimal ComputedTotal) : InvoicePreparation;

    public sealed record Refused(InvoicePreparationRefusal Reason) : InvoicePreparation;
}

/// <summary>Manda la factura. <paramref name="Payload"/> son <b>los mismos bytes</b> que se guardaron al armarla y
/// <paramref name="IdempotencyKey"/> la clave de la fila: un reintento no rearma nada.</summary>
public sealed record InvoiceSendRequest(Guid TenantId, Guid ConnectionId, string Payload, string IdempotencyKey)
{
    public override string ToString() => $"InvoiceSendRequest {{ ConnectionId = {ConnectionId} }}";
}

/// <summary>Por qué el proveedor rechazó la factura.</summary>
public enum InvoiceRejection
{
    /// <summary>Un dato de la factura no es válido: no se creó y el pedido queda libre (en un primer intento).</summary>
    Data,

    /// <summary>Los pagos no suman lo que el proveedor calculó.</summary>
    PaymentsTotal,

    /// <summary>Un error de servicio del proveedor: no dice si la factura quedó creada.</summary>
    ProviderOutage,

    /// <summary>El proveedor rechazó las credenciales de la conexión.</summary>
    CredentialsRejected,
}

/// <summary>Por qué no hubo respuesta.</summary>
public enum InvoiceNoAnswerReason
{
    Timeout,
    Network,
    RateLimited,
    Unavailable,

    /// <summary>La misma clave sigue en curso en el proveedor: otra petición con ella no crea una segunda factura.</summary>
    InProgress,
}

/// <summary>El resultado de mandar la factura.</summary>
public abstract record InvoiceSendResult
{
    private InvoiceSendResult()
    {
    }

    /// <summary>El proveedor la creó (también cuando contesta que ya existía con esa clave). <paramref name="TaxAuthorityId"/> no nulo
    /// quiere decir que ya salió a la DIAN (<c>Stamped</c>).</summary>
    public sealed record Created(string ProviderInvoiceId, string Number, decimal Total, string? TaxAuthorityId) : InvoiceSendResult;

    /// <summary>El proveedor contestó un error. <paramref name="ErrorDetail"/> son sólo códigos del proveedor, nunca su mensaje (el
    /// mensaje repite valores del cliente), salvo el total esperado. <paramref name="AdjustedPayload"/> es la petición con los pagos
    /// corregidos cuando la diferencia es de redondeo: el proveedor la propone y <b>Invoicing decide</b> si la usa.</summary>
    public sealed record Rejected(
        InvoiceRejection Kind, string ErrorDetail, decimal? ExpectedPaymentsTotal, string? AdjustedPayload) : InvoiceSendResult
    {
        public override string ToString() =>
            $"Rejected {{ Kind = {Kind}, ErrorDetail = {ErrorDetail}, ExpectedPaymentsTotal = {ExpectedPaymentsTotal} }}";
    }

    /// <summary>No hay respuesta. <paramref name="MayHaveLeft"/> es <c>false</c> sólo cuando la petición seguro no salió.</summary>
    public sealed record NoAnswer(InvoiceNoAnswerReason Reason, bool MayHaveLeft) : InvoiceSendResult;
}

/// <summary>Una factura que ya existe en el proveedor. Sale <b>siempre</b> de la fila (<c>Invoice.ConnectionId</c>,
/// <c>Invoice.ProviderInvoiceId</c>) y el proveedor se elige por <c>Invoice.ProviderKey</c>, nunca por la asignación vigente de la
/// empresa.</summary>
public sealed record InvoiceProviderRef(Guid TenantId, Guid ConnectionId, string ProviderInvoiceId);

/// <summary>El resultado de enviar a la DIAN una factura ya creada.</summary>
public abstract record InvoiceStampResult
{
    private InvoiceStampResult()
    {
    }

    public sealed record Stamped(string? TaxAuthorityId) : InvoiceStampResult;

    /// <summary>La DIAN la rechazó (o el proveedor la dejó en borrador). <paramref name="ErrorCode"/> es <c>null</c> si el proveedor no
    /// dio ninguno.</summary>
    public sealed record Rejected(string? ErrorCode, string ErrorDetail) : InvoiceStampResult;

    public sealed record NoAnswer(InvoiceNoAnswerReason Reason) : InvoiceStampResult;
}

/// <summary>El resultado de consultar una factura. Falla cerrado: lo que no se entiende es <see cref="Unrecognized"/> y no libera nada.</summary>
public abstract record InvoiceLookupResult
{
    private InvoiceLookupResult()
    {
    }

    public sealed record Found(bool Annulled, bool AcceptedByTaxAuthority, IReadOnlyList<string> ErrorCodes) : InvoiceLookupResult;

    /// <summary>El proveedor dijo sin ambigüedad que ya no existe.</summary>
    public sealed record Deleted : InvoiceLookupResult;

    public sealed record Unrecognized(int? Status) : InvoiceLookupResult;
}

/// <summary>El PDF de una factura, en bytes. QEP nunca lo guarda; el proveedor que da una URL la descarga dentro de su adaptador y la URL
/// no sale de ahí.</summary>
public sealed record InvoicePdf(ReadOnlyMemory<byte> Content)
{
    public override string ToString() => $"InvoicePdf {{ Length = {Content.Length} }}";
}
