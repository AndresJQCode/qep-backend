using Modules.Quotations.Application;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Los canales de WhatsApp del tenant en una prueba (plan 2026-10-21, Zenvia por tenant). Ninguna prueba llama a Zenvia
/// ni a Meta (spec 2026-10-21 D18), así que el host sustituye el adaptador real por este, con un canal por defecto. Una
/// prueba que quiere cero o varios canales cambia <see cref="Channels"/> antes de enviar.
/// </summary>
public sealed class RecordingWhatsAppChannelDirectory : IWhatsAppChannelDirectory
{
    public static readonly WhatsAppChannel Default = new ZenviaWhatsAppChannel(
        Guid.Parse("01900000-0000-7000-8000-00000000c0de"), "Zenvia de prueba", "token-de-prueba", "570000000000",
        "d0e79149-ed61-4784-9883-d86807f46ce5", "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    /// <summary>La conexión de Meta del tenant, para las pruebas que eligen entre dos canales.</summary>
    public static readonly MetaWhatsAppChannel Meta = new(
        Guid.Parse("01900000-0000-7000-8000-00000000be7a"), "Meta de prueba", "573001112233");

    public List<WhatsAppChannel> Channels { get; } = [Default];

    /// <summary>Qué documento pidió cada llamada (spec 2026-11-09 D6).</summary>
    public List<WhatsAppDocument> Documents { get; } = [];

    /// <summary>El canal por defecto y ninguna llamada anotada, como al crear la fábrica (lo llama el pool al devolver el par).</summary>
    public void Reset()
    {
        Channels.Clear();
        Channels.Add(Default);
        lock (Documents)
        {
            Documents.Clear();
        }
    }

    /// <summary>Como el adaptador real (spec 2026-11-09 D6): para un pedido, una Zenvia sin <c>OrderTemplateId</c> no está disponible.
    /// Los demás canales valen para los dos documentos.</summary>
    public Task<IReadOnlyList<WhatsAppChannel>> ListAvailableAsync(Guid tenantId, WhatsAppDocument document, CancellationToken cancellationToken)
    {
        lock (Documents)
        {
            Documents.Add(document);
        }

        return Task.FromResult<IReadOnlyList<WhatsAppChannel>>(
            document == WhatsAppDocument.Order
                ? [.. Channels.Where(channel => channel is not ZenviaWhatsAppChannel { OrderTemplateId: null or "" })]
                : [.. Channels]);
    }
}

/// <summary>Lo que el envío le entregó a Zenvia, sin salir a la red: el canal y el número del documento.</summary>
public sealed class RecordingWhatsAppSender : IWhatsAppSender
{
    private readonly Lock gate = new();
    private readonly List<(WhatsAppChannel Channel, string DocumentNumber)> sent = [];
    private string? lastNumberFormat;

    /// <summary>El formato numérico del tenant con el que se armó el último mensaje (spec 2026-10-23 D-R3).</summary>
    public string? LastNumberFormat
    {
        get
        {
            lock (gate)
            {
                return lastNumberFormat;
            }
        }
    }

    private readonly List<RecordedMessage> messages = [];

    /// <summary>A quién salió cada mensaje (teléfono, nombre y ficha), en orden: lo que <see cref="Sent"/> no dice.</summary>
    public IReadOnlyList<RecordedMessage> Messages
    {
        get
        {
            lock (gate)
            {
                return [.. messages];
            }
        }
    }

    public sealed record RecordedMessage(string DocumentNumber, string? ToPhone, string FullName, Guid? CustomerId);

    public IReadOnlyList<(WhatsAppChannel Channel, string DocumentNumber)> Sent
    {
        get
        {
            lock (gate)
            {
                return [.. sent];
            }
        }
    }

    /// <summary>Si viene, el envío de la cotización la lanza en vez de registrarse (el camino de falla).</summary>
    public Exception? Failure { get; set; }

    private TaskCompletionSource? brake;
    private TaskCompletionSource? reached;

    /// <summary>
    /// Un freno por prueba (spec 2026-12-11): desde acá, el envío que llega al doble se queda esperando hasta <see cref="ReleaseSends"/>,
    /// que es como una prueba reproduce el doble clic sin dormir. Devuelve una tarea que termina cuando un envío ya está dentro del
    /// doble. <see cref="Reset"/> lo suelta, así que no queda puesto para las demás pruebas del host compartido.
    /// </summary>
    public Task HoldSends()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            brake = held;
            reached = entered;
        }

        return entered.Task;
    }

    /// <summary>Suelta el freno de <see cref="HoldSends"/>: el envío que esperaba sigue.</summary>
    public void ReleaseSends()
    {
        TaskCompletionSource? held;
        lock (gate)
        {
            held = brake;
            brake = null;
        }

        held?.TrySetResult();
    }

    /// <summary>Sin mensajes, sin formato, sin freno y sin falla armada, como al crear la fábrica (lo llama el pool al devolver el par).</summary>
    public void Reset()
    {
        ReleaseSends();
        lock (gate)
        {
            messages.Clear();
            sent.Clear();
            lastNumberFormat = null;
            reached = null;
        }

        Failure = null;
    }

    public async Task SendQuotationAsync(
        WhatsAppChannel channel, WhatsAppQuotationMessage message, CancellationToken cancellationToken)
    {
        await WaitIfHeldAsync(cancellationToken);
        if (Failure is { } failure)
        {
            throw failure;
        }

        await Record(channel, message.OrderNumber, message.NumberFormat, message.ToPhone, message.FullName, message.CustomerId, "quotation");
    }

    public async Task SendOrderAsync(
        WhatsAppChannel channel, WhatsAppOrderMessage message, CancellationToken cancellationToken)
    {
        await WaitIfHeldAsync(cancellationToken);
        if (Failure is { } failure)
        {
            throw failure;
        }

        await Record(channel, message.OrderNumber, message.NumberFormat, message.ToPhone, message.FullName, message.CustomerId, "order");
    }

    private async Task WaitIfHeldAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource? held;
        TaskCompletionSource? entered;
        lock (gate)
        {
            held = brake;
            entered = reached;
        }

        if (held is null)
        {
            return;
        }

        entered?.TrySetResult();
        await held.Task.WaitAsync(cancellationToken);
    }

    public Task SendInvoiceAsync(
        WhatsAppChannel channel, WhatsAppInvoiceMessage message, CancellationToken cancellationToken) =>
        Record(channel, message.InvoiceNumber, message.NumberFormat, message.ToPhone, message.FullName, message.CustomerId, "invoice");

    // Como WhatsAppSenderRouter (el que corre de verdad): sin teléfono el envío nunca empezó, con el código del documento.
    private Task Record(
        WhatsAppChannel channel, string documentNumber, string? numberFormat, string? toPhone, string fullName, Guid? customerId, string prefix)
    {
        if (WhatsAppPhone.Normalize(toPhone) is null)
        {
            return Task.FromException(new Modules.Quotations.Domain.QuotationsDomainException(
                $"{prefix}.whatsapp.recipient_missing", "The recipient has no phone number."));
        }

        lock (gate)
        {
            messages.Add(new RecordedMessage(documentNumber, toPhone, fullName, customerId));
            sent.Add((channel, documentNumber));
            lastNumberFormat = numberFormat;
        }

        return Task.CompletedTask;
    }
}
