using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

// Dobles de los puertos que SendQuotationHandler necesita. Registran lo que reciben en vez de
// simularlo: lo que estas pruebas verifican es qué datos salen del handler hacia cada puerto.

/// <summary>Un canal que se cae siempre, para ejercer el camino de falla del envio.</summary>
internal sealed class FailingWhatsAppSender(Exception failure) : IWhatsAppSender
{
    public Task SendQuotationAsync(
        WhatsAppChannel channel, WhatsAppQuotationMessage message, CancellationToken cancellationToken) =>
        Task.FromException(failure);

    public Task SendOrderAsync(
        WhatsAppChannel channel, WhatsAppOrderMessage message, CancellationToken cancellationToken) =>
        Task.FromException(failure);

    public Task SendInvoiceAsync(
        WhatsAppChannel channel, WhatsAppInvoiceMessage message, CancellationToken cancellationToken) =>
        Task.FromException(failure);
}

/// <summary>Los canales del tenant, fijos por prueba (spec 2026-10-21). Replica la única regla por documento del adaptador real
/// (spec 2026-11-09 D6) que un handler puede notar: para un pedido, una Zenvia sin <c>OrderTemplateId</c> no está disponible, y
/// para una factura, una sin <c>InvoiceTemplateId</c>.
/// <see cref="Documents"/> guarda qué documento pidió cada llamada.</summary>
internal sealed class StubWhatsAppChannelDirectory(params WhatsAppChannel[] channels) : IWhatsAppChannelDirectory
{
    public List<WhatsAppDocument> Documents { get; } = [];

    public Task<IReadOnlyList<WhatsAppChannel>> ListAvailableAsync(Guid tenantId, WhatsAppDocument document, CancellationToken cancellationToken)
    {
        Documents.Add(document);
        return Task.FromResult<IReadOnlyList<WhatsAppChannel>>(
            document switch
            {
                WhatsAppDocument.Order => [.. channels.Where(channel => channel is not ZenviaWhatsAppChannel { OrderTemplateId: null or "" })],
                WhatsAppDocument.Invoice => [.. channels.Where(channel => channel is not ZenviaWhatsAppChannel { InvoiceTemplateId: null or "" })],
                _ => channels,
            });
    }
}

/// <summary>La elección del canal en memoria: una sola por tenant, como la tabla. <see cref="Remembered"/> cuenta las
/// escrituras que de verdad entraron.</summary>
internal sealed class InMemoryWhatsAppChannelChoiceStore(Guid? saved = null) : IWhatsAppChannelChoiceStore
{
    public Guid? Saved { get; private set; } = saved;

    public int Remembered { get; private set; }

    public Task<Guid?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(Saved);

    public Task<bool> RememberAsync(
        Guid tenantId, Guid connectionId, Guid? previous, Guid chosenByMemberId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Como la base: con el token ya cancelado no escribe nada.
        cancellationToken.ThrowIfCancellationRequested();
        // Como el SQL: inserta si no hay fila, y reemplaza sólo si la guardada sigue siendo `previous`.
        if (Saved is not null && Saved != previous)
        {
            return Task.FromResult(false);
        }

        Saved = connectionId;
        Remembered++;
        return Task.FromResult(true);
    }

    public Task ReplaceAsync(
        Guid tenantId, Guid connectionId, Guid chosenByMemberId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Saved = connectionId;
        return Task.CompletedTask;
    }
}

/// <summary>El lease del envío en memoria, con la misma regla de la tabla: uno vigente por documento. <see cref="Hold"/> deja uno tomado
/// por «otro envío»; <see cref="IsHeld"/> dice si el lease sigue tomado, que es lo que un envío que terminó tiene que haber soltado.</summary>
internal sealed class InMemoryDocumentSendLeases(Exception? releaseFailure = null) : IDocumentSendLeases
{
    private readonly HashSet<(SendLeaseDocument Kind, Guid DocumentId)> _held = [];

    public void Hold(SendLeaseDocument kind, Guid documentId) => _held.Add((kind, documentId));

    public bool IsHeld(SendLeaseDocument kind, Guid documentId) => _held.Contains((kind, documentId));

    public Task<DateTimeOffset?> TryAcquireAsync(
        Guid tenantId, SendLeaseDocument kind, Guid documentId, TimeSpan duration, CancellationToken cancellationToken) =>
        Task.FromResult<DateTimeOffset?>(_held.Add((kind, documentId)) ? DateTimeOffset.UtcNow.Add(duration) : null);

    public Task ReleaseAsync(
        Guid tenantId, SendLeaseDocument kind, Guid documentId, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        // Como la base: con el token ya cancelado no escribe nada, y el lease queda tomado hasta que vence.
        cancellationToken.ThrowIfCancellationRequested();
        // La base caída: soltar falla y el lease queda tomado hasta que vence.
        if (releaseFailure is not null)
        {
            return Task.FromException(releaseFailure);
        }

        _held.Remove((kind, documentId));
        return Task.CompletedTask;
    }
}

/// <summary>La unidad de trabajo como la real ante un token cancelado: no guarda ni abre transacción. Con <paramref name="failure"/>,
/// guardar falla con esa excepción (la base caída, o el 412 de concurrencia).</summary>
internal sealed class TokenAwareQuotationsUnitOfWork(Exception? failure = null) : IQuotationsUnitOfWork
{
    public int Saves { get; private set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (failure is not null)
        {
            throw failure;
        }

        Saves++;
        return Task.FromResult(1);
    }

    public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IQuotationsTransaction>(new NoOpQuotationsTransaction());
    }

    public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public void DiscardPendingChanges()
    {
    }
}

/// <summary>El proveedor acepta el mensaje (queda anotado en <paramref name="inner"/>) y justo después el request se cancela: el caso en
/// que el cliente cierra la pestaña cuando el WhatsApp ya salió.</summary>
internal sealed class CancelWhenAcceptedWhatsAppSender(RecordingWhatsAppSender inner, CancellationTokenSource request) : IWhatsAppSender
{
    public async Task SendQuotationAsync(
        WhatsAppChannel channel, WhatsAppQuotationMessage message, CancellationToken cancellationToken)
    {
        await inner.SendQuotationAsync(channel, message, cancellationToken);
        await request.CancelAsync();
    }

    public async Task SendOrderAsync(
        WhatsAppChannel channel, WhatsAppOrderMessage message, CancellationToken cancellationToken)
    {
        await inner.SendOrderAsync(channel, message, cancellationToken);
        await request.CancelAsync();
    }

    public async Task SendInvoiceAsync(
        WhatsAppChannel channel, WhatsAppInvoiceMessage message, CancellationToken cancellationToken)
    {
        await inner.SendInvoiceAsync(channel, message, cancellationToken);
        await request.CancelAsync();
    }
}

internal static class WhatsAppChannels
{
    public const string OrderTemplateId = "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d";

    public const string InvoiceTemplateId = "5f6e7d8c-9b0a-4c1d-8e2f-3a4b5c6d7e8f";

    public static ZenviaWhatsAppChannel Any(
        Guid? connectionId = null, string? orderTemplateId = OrderTemplateId, string? invoiceTemplateId = InvoiceTemplateId) =>
        new(connectionId ?? Guid.CreateVersion7(), "Zenvia de prueba", "token-de-prueba", "570000000000",
            "d0e79149-ed61-4784-9883-d86807f46ce5", orderTemplateId, invoiceTemplateId);

    public static MetaWhatsAppChannel Meta(Guid? connectionId = null) =>
        new(connectionId ?? Guid.CreateVersion7(), "Meta de prueba", "573001112233");
}

/// <summary>Lo que el router le entregó a Zenvia.</summary>
internal sealed class RecordingZenviaSender : IZenviaWhatsAppSender
{
    public List<(ZenviaWhatsAppChannel Channel, WhatsAppQuotationMessage Message)> Quotations { get; } = [];

    public List<(ZenviaWhatsAppChannel Channel, WhatsAppOrderMessage Message)> Orders { get; } = [];

    public Task SendQuotationAsync(
        ZenviaWhatsAppChannel channel, WhatsAppQuotationMessage message, CancellationToken cancellationToken)
    {
        Quotations.Add((channel, message));
        return Task.CompletedTask;
    }

    public List<(ZenviaWhatsAppChannel Channel, WhatsAppInvoiceMessage Message)> Invoices { get; } = [];

    public Task SendOrderAsync(
        ZenviaWhatsAppChannel channel, WhatsAppOrderMessage message, CancellationToken cancellationToken)
    {
        Orders.Add((channel, message));
        return Task.CompletedTask;
    }

    public Task SendInvoiceAsync(
        ZenviaWhatsAppChannel channel, WhatsAppInvoiceMessage message, CancellationToken cancellationToken)
    {
        Invoices.Add((channel, message));
        return Task.CompletedTask;
    }
}

/// <summary>Lo que el router le entregó a Meta: el canal, el teléfono ya normalizado y el mensaje.</summary>
internal sealed class RecordingMetaSender : IMetaWhatsAppSender
{
    public List<(MetaWhatsAppChannel Channel, string WaId, WhatsAppQuotationMessage Message)> Quotations { get; } = [];

    public List<(MetaWhatsAppChannel Channel, string WaId, WhatsAppOrderMessage Message)> Orders { get; } = [];

    public Task SendQuotationAsync(
        MetaWhatsAppChannel channel, string waId, WhatsAppQuotationMessage message, CancellationToken cancellationToken)
    {
        Quotations.Add((channel, waId, message));
        return Task.CompletedTask;
    }

    public List<(MetaWhatsAppChannel Channel, string WaId, WhatsAppInvoiceMessage Message)> Invoices { get; } = [];

    public Task SendOrderAsync(
        MetaWhatsAppChannel channel, string waId, WhatsAppOrderMessage message, CancellationToken cancellationToken)
    {
        Orders.Add((channel, waId, message));
        return Task.CompletedTask;
    }

    public Task SendInvoiceAsync(
        MetaWhatsAppChannel channel, string waId, WhatsAppInvoiceMessage message, CancellationToken cancellationToken)
    {
        Invoices.Add((channel, waId, message));
        return Task.CompletedTask;
    }
}

internal sealed class RecordingQuotationSendFailureLog : IQuotationSendFailureLog
{
    public QuotationHistoryEntry? HistoryEntry { get; private set; }

    public Task RecordAsync(
        QuotationHistoryEntry historyEntry,
        CancellationToken cancellationToken)
    {
        HistoryEntry = historyEntry;
        return Task.CompletedTask;
    }
}

internal sealed class RecordingWhatsAppSender : IWhatsAppSender
{
    public WhatsAppQuotationMessage? Sent { get; private set; }

    public WhatsAppChannel? Channel { get; private set; }

    public Task SendQuotationAsync(
        WhatsAppChannel channel, WhatsAppQuotationMessage message, CancellationToken cancellationToken)
    {
        Channel = channel;
        Sent = message;
        return Task.CompletedTask;
    }

    public WhatsAppOrderMessage? SentOrder { get; private set; }

    public Task SendOrderAsync(
        WhatsAppChannel channel, WhatsAppOrderMessage message, CancellationToken cancellationToken)
    {
        Channel = channel;
        SentOrder = message;
        return Task.CompletedTask;
    }

    public WhatsAppInvoiceMessage? SentInvoice { get; private set; }

    public Task SendInvoiceAsync(
        WhatsAppChannel channel, WhatsAppInvoiceMessage message, CancellationToken cancellationToken)
    {
        Channel = channel;
        SentInvoice = message;
        return Task.CompletedTask;
    }
}

internal sealed class StubQuotationFileLookup(string downloadUrl) : IQuotationFileLookup
{
    public string? RequestedFileName { get; private set; }

    public Task<QuotationFileRef?> FindAsync(
        Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult<QuotationFileRef?>(
            new QuotationFileRef(fileId, tenantId, "application/pdf", 1024, IsAvailable: true));

    public Task<IReadOnlyDictionary<Guid, QuotationFileRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, QuotationFileRef>>(fileIds.Distinct().ToDictionary(
            fileId => fileId, fileId => new QuotationFileRef(fileId, tenantId, "application/pdf", 1024, IsAvailable: true)));

    public Task<string> CreateDownloadUrlAsync(
        Guid tenantId, Guid fileId, string downloadFileName, CancellationToken cancellationToken)
    {
        RequestedFileName = downloadFileName;
        return Task.FromResult(downloadUrl);
    }
}

internal sealed class StubQuotationCustomerLookup(QuotationCustomerRef customer)
    : IQuotationCustomerLookup
{
    /// <summary>Los nombres que resuelve <see cref="FindNamesAsync"/>. Arranca con el cliente
    /// base; una prueba agrega los otros clientes que su listado necesita, y deja afuera al que
    /// quiere ver como "no encontrado".</summary>
    public Dictionary<Guid, string> Names { get; } = new() { [customer.Id] = customer.Name };

    /// <summary>Cuantas veces se pidieron nombres. La razon de ser del puerto batch es que el
    /// listado resuelva todas sus filas en una sola ida, asi que el conteo es la asercion.</summary>
    public int FindNamesCalls { get; private set; }

    public IReadOnlyCollection<Guid> LastRequestedIds { get; private set; } = [];

    /// <summary>Cuántas veces se pidió la ficha: las reglas que no deben leer al cliente lo afirman con esto.</summary>
    public int FindCalls { get; private set; }

    /// <summary>Con true, <see cref="FindAsync"/> no resuelve al cliente (borrado o de otro tenant).</summary>
    public bool Unresolvable { get; init; }

    /// <summary>El id de la última ficha pedida.</summary>
    public Guid? LastFoundClientId { get; private set; }

    public Task<QuotationCustomerRef?> FindAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken)
    {
        FindCalls++;
        LastFoundClientId = clientId;
        return Task.FromResult<QuotationCustomerRef?>(Unresolvable ? null : customer);
    }

    /// <summary>Los ids que el filtro por NIT debe resolver. Vacío por defecto, igual que
    /// <see cref="IdsByCuc"/>: la prueba que ejerce ese filtro los siembra, y el doble no inventa
    /// ninguna regla sobre cómo es un NIT.</summary>
    public HashSet<Guid> IdsByIdentification { get; } = [];

    public Task<IReadOnlySet<Guid>> SearchIdsByIdentificationAsync(
        Guid tenantId, string term, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(IdsByIdentification);

    /// <summary>Los ids que el filtro por CUC debe resolver. Vacio por defecto: la prueba que
    /// ejerce ese filtro los siembra.</summary>
    public HashSet<Guid> IdsByCuc { get; } = [];

    public string? LastCucTerm { get; private set; }

    /// <summary>Los ids que la búsqueda por nombre debe resolver. Vacío por defecto: la prueba que la ejerce los siembra.</summary>
    public HashSet<Guid> IdsByName { get; } = [];

    /// <summary>Cuántas veces se buscó por nombre: sin término no se consulta a Customers.</summary>
    public int SearchByNameCalls { get; private set; }

    public Task<IReadOnlySet<Guid>> SearchIdsByNameAsync(Guid tenantId, string term, CancellationToken cancellationToken)
    {
        SearchByNameCalls++;
        return Task.FromResult<IReadOnlySet<Guid>>(IdsByName);
    }

    public Task<IReadOnlySet<Guid>> SearchIdsByCucAsync(
        Guid tenantId, string term, CancellationToken cancellationToken)
    {
        LastCucTerm = term;
        return Task.FromResult<IReadOnlySet<Guid>>(IdsByCuc);
    }

    /// <summary>Los ids que la búsqueda por nombre o razón social debe resolver. Vacío por defecto: la prueba que la ejerce los
    /// siembra.</summary>
    public HashSet<Guid> IdsByNameOrBusinessName { get; } = [];

    /// <summary>El término de la última búsqueda por nombre o razón social; null si no se consultó.</summary>
    public string? LastNameOrBusinessNameTerm { get; private set; }

    public Task<IReadOnlySet<Guid>> SearchIdsByNameOrBusinessNameAsync(
        Guid tenantId, string term, CancellationToken cancellationToken)
    {
        LastNameOrBusinessNameTerm = term;
        return Task.FromResult<IReadOnlySet<Guid>>(IdsByNameOrBusinessName);
    }

    public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> clientIds, CancellationToken cancellationToken)
    {
        FindNamesCalls++;
        LastRequestedIds = clientIds;
        return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            clientIds
                .Where(Names.ContainsKey)
                .Distinct()
                .ToDictionary(id => id, id => Names[id]));
    }

    /// <summary>Las fichas completas que <see cref="FindManyAsync"/> resuelve. Arranca con el
    /// cliente base, igual que <see cref="Names"/>; una prueba agrega los otros clientes que su
    /// lote necesita.</summary>
    public Dictionary<Guid, QuotationCustomerRef> Refs { get; } = new() { [customer.Id] = customer };

    public int FindManyCalls { get; private set; }

    /// <summary>Los contactos (sin fusionar) del cliente base, tal como los entrega el puerto. Un id que no está acá es
    /// "no es contacto de este cliente": de otra empresa, de otro tenant, fusionado o el propio cliente. El doble no
    /// reimplementa esa exclusión (es del puerto de Customers), sólo responde lo que el puerto respondería.</summary>
    public List<QuotationClientContact> Contacts { get; } = [];

    public int FindContactCalls { get; private set; }

    public int ListContactsCalls { get; private set; }

    public Task<QuotationClientContact?> FindContactAsync(
        Guid tenantId, Guid clientId, Guid contactId, CancellationToken cancellationToken)
    {
        FindContactCalls++;
        return Task.FromResult(
            clientId == customer.Id
                ? Contacts.FirstOrDefault(contact => contact.Id == contactId)
                : null);
    }

    public Task<IReadOnlyList<QuotationClientContact>> ListContactsAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken)
    {
        ListContactsCalls++;
        return Task.FromResult<IReadOnlyList<QuotationClientContact>>(
            clientId == customer.Id ? [.. Contacts] : []);
    }

    public Task<IReadOnlyDictionary<Guid, QuotationCustomerRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> clientIds, CancellationToken cancellationToken)
    {
        FindManyCalls++;
        return Task.FromResult<IReadOnlyDictionary<Guid, QuotationCustomerRef>>(
            clientIds
                .Where(Refs.ContainsKey)
                .Distinct()
                .ToDictionary(id => id, id => Refs[id]));
    }
}

/// <summary><paramref name="resolves"/> en false simula la membresía que ya no es del tenant: el
/// adaptador real la deja fuera del diccionario, que no es lo mismo que devolverla sin correo ni
/// nombre. <see cref="Requests"/> guarda los ids de cada llamada, para fijar que se pide por lote
/// y con ids distintos.</summary>
internal sealed class StubQuotationAdvisorLookup(
    string? email = null, string? displayName = null, bool resolves = true, int? advisorCode = null)
    : IQuotationAdvisorLookup
{
    public int FindCalls { get; private set; }

    public List<IReadOnlyCollection<Guid>> Requests { get; } = [];

    public Task<IReadOnlyDictionary<Guid, QuotationAdvisor>> FindAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> membershipIds,
        CancellationToken cancellationToken)
    {
        FindCalls++;
        Requests.Add(membershipIds);
        return Task.FromResult<IReadOnlyDictionary<Guid, QuotationAdvisor>>(
            membershipIds
                .Where(_ => resolves)
                .Distinct()
                .ToDictionary(id => id, _ => new QuotationAdvisor(email, displayName, advisorCode)));
    }
}

/// <summary>El nombre de la tienda por clave externa (spec 2026-12-05 §3.4). Devuelve sólo las claves sembradas en
/// <see cref="Names"/> y anota cada llamada, para fijar que se pide una vez por página y sólo con filas de Shopify.</summary>
internal sealed class StubOrderStoreNameLookup : IOrderStoreNameLookup
{
    public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);

    public List<(OrderSource Source, IReadOnlyCollection<string> Keys)> Requests { get; } = [];

    public Task<IReadOnlyDictionary<string, string>> FindAsync(
        Guid tenantId, OrderSource source, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken)
    {
        Requests.Add((source, externalKeys));
        return Task.FromResult<IReadOnlyDictionary<string, string>>(
            externalKeys
                .Where(Names.ContainsKey)
                .Distinct()
                .ToDictionary(key => key, key => Names[key], StringComparer.Ordinal));
    }
}

internal sealed class StubQuotationRepository(Quotation quotation) : IQuotationRepository
{
    /// <summary>La cotizacion que el doble devuelve, para poder mirar en que estado quedo
    /// despues de que el handler corrio.</summary>
    public Quotation Quotation => quotation;

    /// <summary>Las entradas de historial que el handler agregó, en orden. Un envío y un
    /// reenvío difieren en el tipo de evento y en nada más, así que el historial es lo único
    /// que los distingue después del hecho.</summary>
    public List<QuotationHistoryEntry> HistoryEntries { get; } = [];

    /// <summary>Las cotizaciones que el handler dio de alta.</summary>
    public List<Quotation> Added { get; } = [];

    /// <summary>Lo ya confirmado, además de la cotización base: cada prueba lo llena para que se encuentre por clave y
    /// por id. Vacío, el doble responde como siempre.</summary>
    public List<Quotation> Stored { get; } = [];

    /// <summary>La copia que otra petición confirma justo después de la primera búsqueda por clave: la primera no la ve
    /// y las siguientes sí.</summary>
    public Quotation? AppearsAfterFirstKeyLookup { get; set; }

    /// <summary>Cotizaciones de proyecto ya creadas por <paramref name="createdBy"/> en <paramref name="createdAt"/>.</summary>
    public void StoreProjectPlans(Guid tenantId, MemberId createdBy, DateTimeOffset createdAt, int count) =>
        Stored.AddRange(Enumerable.Range(0, count).Select(_ => Quotation.CreateProjectPlan(
            QuotationId.New(), tenantId, "QUO-2026-0100", Guid.CreateVersion7(), createdBy,
            new ProjectPlanHeader("Ya creada", "Pedido", createdBy.Value, null), "COP", false, [], createdBy, createdAt)));

    public Task<Quotation?> FindAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<Quotation?>(ById(tenantId, quotationId));

    public Task<Quotation?> FindUntrackedAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<Quotation?>(ById(tenantId, quotationId));

    private Quotation ById(Guid tenantId, QuotationId quotationId) =>
        Stored.FirstOrDefault(stored => stored.TenantId == tenantId && stored.Id == quotationId) ?? quotation;

    public Task<Quotation?> FindByEstimationTaskAsync(
        Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
        Task.FromResult(quotation.ProjectEstimationTaskId == taskId ? quotation : null);

    // En memoria no hay filas que bloquear.
    public Task LockAsync(Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IReadOnlyList<QuotationId>> ListDraftIdsFollowingCustomerAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<QuotationId>>(
        [
            .. Stored.Prepend(quotation)
                .Where(stored => stored.TenantId == tenantId && stored.ClientId == clientId && stored.FollowsLiveData)
                .OrderBy(stored => stored.CreatedAt)
                .Select(stored => stored.Id),
        ]);

    public Task<QuotationHeader?> FindHeaderAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<QuotationHeader?>(new QuotationHeader(quotation.Kind, quotation.ClientId));

    public Task<IReadOnlySet<Guid>> FindIdsWithItemsAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(
            quotation.Items.Count > 0 && quotationIds.Contains(quotation.Id)
                ? new HashSet<Guid> { quotation.Id.Value }
                : []);

    public Task<IReadOnlySet<Guid>> FindIdsRequiringShippingAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(
            quotation.RequiresShipping && quotationIds.Contains(quotation.Id)
                ? new HashSet<Guid> { quotation.Id.Value }
                : []);

    public Task<Quotation?> FindByExternalKeyAsync(
        Guid tenantId, string externalKey, CancellationToken cancellationToken)
    {
        var found = Stored.FirstOrDefault(
            stored => stored.TenantId == tenantId && stored.ExternalKey == externalKey);
        if (AppearsAfterFirstKeyLookup is { } concurrent)
        {
            AppearsAfterFirstKeyLookup = null;
            Stored.Add(concurrent);
        }

        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<DateTimeOffset>> ListProjectPlanCreationsSinceAsync(
        Guid tenantId, MemberId createdBy, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DateTimeOffset>>(
        [
            .. Stored
                .Where(stored => stored.TenantId == tenantId && stored.CreatedBy == createdBy
                    && stored.ProjectStage != null && stored.CreatedAt > since)
                .Select(stored => stored.CreatedAt)
                .OrderByDescending(at => at),
        ]);

    public Task<IReadOnlyDictionary<QuotationId, string>> FindNumbersAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<QuotationId, string>>(
            quotationIds.Contains(quotation.Id)
                ? new Dictionary<QuotationId, string> { [quotation.Id] = quotation.QuotationNumber }
                : new Dictionary<QuotationId, string>());

    public Task<(IReadOnlyList<Quotation> Items, int Total)> SearchAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        Task.FromResult<(IReadOnlyList<Quotation>, int)>(([quotation], 1));

    public Task<(IReadOnlyList<Quotation> Items, int Total)> SearchProjectPlansAsync(
        Guid tenantId,
        string? search,
        IReadOnlyCollection<Guid>? searchClientIds,
        ProjectQuotationStage? stage,
        QuotationStatus? status,
        MemberId? leadId,
        ProjectQuotationSort sort,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        Task.FromResult<(IReadOnlyList<Quotation>, int)>(([], 0));

    public Task<IReadOnlyDictionary<Guid, int>> CountProjectPlansByRoleAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int>());

    public Task<IReadOnlyList<Quotation>> ListApprovedProjectPlansAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Quotation>>([]);

    public Task<IReadOnlyList<Quotation>> ListForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        QuotationExportCursor? after,
        int limit,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Quotation>>(after is null ? [quotation] : []);

    public Task<bool> AnyForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        CancellationToken cancellationToken) =>
        Task.FromResult(true);

    public void Add(Quotation quotation) => Added.Add(quotation);

    /// <summary>El PDF que el caso de uso escribio, o el que ya estaba: se puede sembrar antes
    /// de ejercitar para probar el camino en que no hace falta regenerarlo.</summary>
    public QuotationPdf? Pdf { get; set; }

    public void AddHistoryEntry(QuotationHistoryEntry entry) => HistoryEntries.Add(entry);

    public Task<QuotationPdf?> FindPdfAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult(Pdf);

    public void AddPdf(QuotationPdf pdf) => Pdf = pdf;

    public Task<IReadOnlyList<QuotationHistoryEntry>> ListHistoryAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<QuotationHistoryEntry>>([]);
}

internal sealed class NoOpQuotationsUnitOfWork : IQuotationsUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IQuotationsTransaction>(new NoOpQuotationsTransaction());

    public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public void DiscardPendingChanges()
    {
    }
}

/// <summary>Sin base no hay nada que confirmar ni deshacer: las pruebas unitarias que la piden
/// afirman sobre los dobles, no sobre la transacción.</summary>
internal sealed class NoOpQuotationsTransaction : IQuotationsTransaction
{
    public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Registra las acciones publicadas. Enviar y reenviar son la misma llamada al canal
/// de WhatsApp: la auditoría es donde queda escrito cuál de las dos fue.</summary>
internal sealed class RecordingQuotationAuditPublisher : IQuotationAuditPublisher
{
    public List<string> Actions { get; } = [];

    /// <summary>Lo publicado con <see cref="Publish"/>, con su actor: la fase 3 audita con <c>Guid.Empty</c> lo que hace el
    /// distribuidor (D-22).</summary>
    public List<(string Action, Guid ActorId)> Entries { get; } = [];

    public void Publish(
        Guid tenantId, Guid actorId, string action, string resourceId,
        string outcome, DateTimeOffset occurredAt)
    {
        Actions.Add(action);
        Entries.Add((action, actorId));
    }

    /// <summary>Los detalles de cada <see cref="PublishWithDetails"/>, en orden.</summary>
    public List<IReadOnlyDictionary<string, string?>> Details { get; } = [];

    public void PublishWithDetails(
        Guid tenantId, Guid actorId, string action, string resourceId,
        string outcome, DateTimeOffset occurredAt, IReadOnlyDictionary<string, string?> details)
    {
        Actions.Add(action);
        Details.Add(details);
    }

    public void PublishByIntegration(
        Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
        Actions.Add(action);

    public void PublishBySystem(
        Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
        Actions.Add(action);
}

/// <summary>El camino atómico de auditoría de Quotations (tarjeta 604): anota cada entrada que el handler pidió escribir.</summary>
internal sealed class RecordingQuotationAuditRecorder : IQuotationAuditRecorder
{
    public List<(Guid TenantId, Guid ActorId, string Action, string ResourceId, DateTimeOffset OccurredAt)> Entries { get; } = [];

    public void Record(Guid tenantId, Guid actorId, string action, string resourceId, DateTimeOffset occurredAt) =>
        Entries.Add((tenantId, actorId, action, resourceId, occurredAt));
}

internal sealed class NoOpQuotationAuditPublisher : IQuotationAuditPublisher
{
    public void Publish(
        Guid tenantId, Guid actorId, string action, string resourceId,
        string outcome, DateTimeOffset occurredAt)
    {
    }

    public void PublishWithDetails(
        Guid tenantId, Guid actorId, string action, string resourceId,
        string outcome, DateTimeOffset occurredAt, IReadOnlyDictionary<string, string?> details)
    {
    }

    public void PublishByIntegration(
        Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt)
    {
    }

    public void PublishBySystem(
        Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt)
    {
    }
}

/// <summary>Lo que otros módulos tienen de un pedido (tarjeta 606): guía o bodega, sí o no.</summary>
internal sealed class FixedOrderDeletionBlockers(bool any) : IOrderDeletionBlockers
{
    public Task<bool> AnyAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult(any);
}

/// <summary>Un sujeto sin membresía activa en el tenant: <see cref="QuotationAdvisorResolver"/> responde 403.</summary>
internal sealed class NoMembershipDirectory : IMembershipDirectory
{
    public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(
        Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<string>?>(null);

    public Task<Guid?> FindActiveMembershipIdAsync(
        Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(null);

    public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(
        Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);
}

internal sealed class StubMembershipDirectory(Guid membershipId) : IMembershipDirectory
{
    public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(
        Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<string>?>([]);

    public Task<Guid?> FindActiveMembershipIdAsync(
        Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(membershipId);

    public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(
        Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([membershipId]);
}

/// <summary>Concede todo salvo lo que se le nombre: casi toda prueba quiere un sujeto que puede
/// hacer lo que el caso de uso pide, y las que miran un permiso puntual solo tienen que decir
/// cual falta.</summary>
internal sealed class StubExecutionContext(
    Guid subjectId, Guid tenantId, params string[] deniedPermissions) : IExecutionContext
{
    public Guid SubjectId { get; } = subjectId;

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => !deniedPermissions.Contains(permission);
}

/// <summary>Un sujeto del tenant correcto al que le falta el permiso: la mitad de
/// <c>QuotationsAuthorization</c> que <see cref="StubExecutionContext"/> no deja ejercer.</summary>
internal sealed class PermissionlessExecutionContext(Guid subjectId, Guid tenantId) : IExecutionContext
{
    public Guid SubjectId { get; } = subjectId;

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => false;
}

internal sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; } = now;
}

/// <summary>El calendario de un tenant en un huso fijo, Bogotá por defecto (spec 2026-09-17). Anota
/// por qué tenant se preguntó: un proceso que recorre tenants pide uno por tenant.</summary>
internal sealed class FixedTenantClock(DateTimeOffset utcNow, string timeZoneId = "America/Bogota") : ITenantClock
{
    public List<Guid> RequestedTenantIds { get; } = [];

    public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        RequestedTenantIds.Add(tenantId);
        return Task.FromResult(new TenantCalendar(utcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)));
    }
}

/// <summary>La moneda por defecto de un tenant, COP si no se dice otra. Anota por qué tenant se
/// preguntó, mismo criterio que <see cref="FixedTenantClock"/>.</summary>
public sealed class FixedTenantDefaultCurrency(string currency = "COP") : ITenantDefaultCurrency
{
    public List<Guid> RequestedTenantIds { get; } = [];

    public Task<string> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        RequestedTenantIds.Add(tenantId);
        return Task.FromResult(currency);
    }
}

/// <summary>Los filtros con que se preguntó por filas o se leyó para exportar, ya como instantes:
/// desde inclusivo y antes-de exclusivo (spec 2026-09-17, punto 3).</summary>
internal sealed record RecordedExportSearch(
    Guid? ClientId,
    IReadOnlyCollection<Guid>? ClientIds,
    MemberId? AdvisorId,
    QuotationStatus? Status,
    DateTimeOffset? CreatedFrom,
    DateTimeOffset? CreatedBefore,
    string? QuotationNumber);

/// <summary>Varias cotizaciones para el listado — <see cref="StubQuotationRepository"/> devuelve
/// siempre una sola, y lo que verifica <c>ListQuotationsHandlerTests</c> es justamente cómo se
/// resuelven los nombres de varias filas (y de filas que repiten cliente) de una sola vez.</summary>
internal sealed class StubQuotationListRepository(params Quotation[] quotations)
    : IQuotationRepository
{
    public Task<Quotation?> FindAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<Quotation?>(quotations.FirstOrDefault());

    public Task<Quotation?> FindUntrackedAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<Quotation?>(quotations.FirstOrDefault());

    public Task<Quotation?> FindByEstimationTaskAsync(
        Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
        Task.FromResult(quotations.FirstOrDefault(value => value.ProjectEstimationTaskId == taskId));

    public Task LockAsync(Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<QuotationId>> ListDraftIdsFollowingCustomerAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<QuotationHeader?> FindHeaderAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult(
            quotations.FirstOrDefault() is { } first ? new QuotationHeader(first.Kind, first.ClientId) : null);

    public Task<(IReadOnlyList<Quotation> Items, int Total)> SearchAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        Task.FromResult<(IReadOnlyList<Quotation>, int)>((quotations, quotations.Length));

    public Task<IReadOnlyList<DateTimeOffset>> ListProjectPlanCreationsSinceAsync(
        Guid tenantId, MemberId createdBy, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DateTimeOffset>>([]);

    /// <summary>Los ids de cliente con que se pidió la última búsqueda de cotizaciones de proyecto.</summary>
    public IReadOnlyCollection<Guid>? LastSearchClientIds { get; private set; }

    public Task<(IReadOnlyList<Quotation> Items, int Total)> SearchProjectPlansAsync(
        Guid tenantId,
        string? search,
        IReadOnlyCollection<Guid>? searchClientIds,
        ProjectQuotationStage? stage,
        QuotationStatus? status,
        MemberId? leadId,
        ProjectQuotationSort sort,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        LastSearchClientIds = searchClientIds;
        return Task.FromResult<(IReadOnlyList<Quotation>, int)>((quotations, quotations.Length));
    }

    public Task<IReadOnlyDictionary<Guid, int>> CountProjectPlansByRoleAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int>());

    public Task<IReadOnlyList<Quotation>> ListApprovedProjectPlansAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Quotation>>([]);

    /// <summary>Cuantas veces se leyo para exportar. Una exportacion rechazada (sin permiso, rango
    /// invalido) no debe llegar a leer nada, y el conteo es la asercion.</summary>
    public int ExportCalls { get; private set; }

    /// <summary>Los filtros con que se pidio la ultima exportacion, para comprobar que el Excel
    /// filtra con lo mismo que el listado.</summary>
    public RecordedExportSearch? LastExportSearch { get; private set; }

    /// <summary>La clave con que se pidió cada lote, en orden: el primero sin clave y cada uno de
    /// los siguientes con la de la última fila del anterior (keyset, D8).</summary>
    public List<QuotationExportCursor?> ExportCursors { get; } = [];

    // Honra el contrato de `clientIds` (vacio = ninguna fila) porque es lo que hace que un NIT
    // sin cliente termine en un Excel vacio, y el orden y la condición del keyset porque es lo que
    // hace que el procesador corte. El resto de los filtros son de la consulta SQL y los cubren
    // las pruebas de integracion.
    public Task<IReadOnlyList<Quotation>> ListForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        QuotationExportCursor? after,
        int limit,
        CancellationToken cancellationToken)
    {
        ExportCalls++;
        ExportCursors.Add(after);
        LastExportSearch = new RecordedExportSearch(
            clientId, clientIds, advisorId, status, createdFrom, createdBefore, quotationNumber);
        IReadOnlyList<Quotation> rows = (clientIds is null
                ? quotations
                : quotations.Where(quotation => clientIds.Contains(quotation.ClientId)))
            .Where(quotation => after is null
                || quotation.CreatedAt < after.CreatedAt
                || (quotation.CreatedAt == after.CreatedAt
                    && string.CompareOrdinal(quotation.QuotationNumber, after.QuotationNumber) < 0))
            .OrderByDescending(quotation => quotation.CreatedAt)
            .ThenByDescending(quotation => quotation.QuotationNumber, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
        return Task.FromResult(rows);
    }

    /// <summary>Cuántas veces se preguntó si había filas. Un pedido rechazado por permiso o
    /// rango no llega a preguntar, y el conteo es la aserción.</summary>
    public int AnyCalls { get; private set; }

    // Mismo contrato de `clientIds` que ListForExportAsync: un NIT sin cliente es "ninguna fila".
    public Task<bool> AnyForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        CancellationToken cancellationToken)
    {
        AnyCalls++;
        LastExportSearch = new RecordedExportSearch(
            clientId, clientIds, advisorId, status, createdFrom, createdBefore, quotationNumber);
        return Task.FromResult(clientIds is null
            ? quotations.Length > 0
            : quotations.Any(quotation => clientIds.Contains(quotation.ClientId)));
    }

    /// <summary>Contesta desde las cotizaciones sembradas, igual que la consulta real: la fila
    /// del listado necesita saber si hay lineas aunque la busqueda no las traiga.</summary>
    public Task<IReadOnlySet<Guid>> FindIdsWithItemsAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(
            quotations
                .Where(quotation =>
                    quotation.Items.Count > 0 && quotationIds.Contains(quotation.Id))
                .Select(quotation => quotation.Id.Value)
                .ToHashSet());

    public Task<IReadOnlySet<Guid>> FindIdsRequiringShippingAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(
            quotations
                .Where(quotation => quotation.RequiresShipping && quotationIds.Contains(quotation.Id))
                .Select(quotation => quotation.Id.Value)
                .ToHashSet());

    public Task<Quotation?> FindByExternalKeyAsync(
        Guid tenantId, string externalKey, CancellationToken cancellationToken) =>
        Task.FromResult<Quotation?>(null);

    public Task<IReadOnlyDictionary<QuotationId, string>> FindNumbersAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<QuotationId, string>>(
            quotations
                .Where(quotation => quotationIds.Contains(quotation.Id))
                .ToDictionary(quotation => quotation.Id, quotation => quotation.QuotationNumber));

    public void Add(Quotation quotation)
    {
    }

    public void AddHistoryEntry(QuotationHistoryEntry entry)
    {
    }

    public Task<QuotationPdf?> FindPdfAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<QuotationPdf?>(null);

    public void AddPdf(QuotationPdf pdf)
    {
    }

    public Task<IReadOnlyList<QuotationHistoryEntry>> ListHistoryAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<QuotationHistoryEntry>>([]);
}

internal sealed class CountingPdfRenderer(Exception? failure = null) : IQuotationPdfRenderer
{
    public int Calls { get; private set; }

    public QuotationPdfDocument? Last { get; private set; }

    public Task<byte[]> RenderAsync(
        QuotationPdfDocument document, CancellationToken cancellationToken)
    {
        Calls++;
        Last = document;
        // `qcode-pdf` caído: con `failure`, renderizar lanza.
        if (failure is not null)
        {
            return Task.FromException<byte[]>(failure);
        }

        return Task.FromResult<byte[]>([0x25, 0x50, 0x44, 0x46]);
    }
}

/// <summary>El contenido configurable del PDF que ve el proveedor (spec 2026-11-16): vacío salvo que la prueba lo cambie.</summary>
internal sealed class StubPdfContentStore : IPdfContentStore
{
    public PdfContent Content { get; set; } = PdfContent.Empty;

    public Task<PdfContent> GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(Content);

    public Task SaveAsync(Guid tenantId, PdfContent content, CancellationToken cancellationToken)
    {
        Content = content;
        return Task.CompletedTask;
    }

    public Task InvalidateQuotationPdfsAsync(Guid tenantId, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>El logo que el export ve, mutable entre dos llamados de la misma prueba — así se
/// puede simular que el tenant cambió de logo entre dos exportaciones (spec 2026-09-19, decisión
/// 10).</summary>
internal sealed class StubQuotationLogoLookup : IQuotationLogoLookup
{
    public QuotationLogoRef? Logo { get; set; }

    /// <summary>Los bytes que devuelve <see cref="ReadAsync"/>; null simula un logo que el
    /// adaptador no pudo leer.</summary>
    public byte[]? Content { get; set; } = [0x89, 0x50, 0x4E, 0x47];

    public Task<QuotationLogoRef?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Logo);

    public Task<byte[]?> ReadAsync(QuotationLogoRef reference, CancellationToken cancellationToken) =>
        Task.FromResult(Content);
}

internal sealed class RecordingPdfStorage(string downloadUrl) : IQuotationPdfStorage
{
    public int Saves { get; private set; }

    public string? RequestedFileName { get; private set; }

    public Task<string> SaveAsync(
        Guid tenantId, QuotationId quotationId, byte[] content, CancellationToken cancellationToken)
    {
        Saves++;
        return Task.FromResult($"quotations/tenants/{tenantId:N}/{Saves}.pdf");
    }

    /// <summary>El pedido de cada PDF de pedido guardado, en orden.</summary>
    public List<OrderId> SavedOrders { get; } = [];

    public Task<string> SaveOrderAsync(
        Guid tenantId, OrderId orderId, byte[] content, CancellationToken cancellationToken)
    {
        SavedOrders.Add(orderId);
        return Task.FromResult($"quotations/tenants/{tenantId:N}/orders/{SavedOrders.Count}.pdf");
    }

    /// <summary>La URL publica que se le entrega a Meta. Distinta de la firmada a proposito:
    /// asi una prueba puede afirmar cual de las dos salio hacia WhatsApp.</summary>
    public const string PublicUrl = "https://assets-qep.example.co/quotations/abc.pdf";

    public string? PublishedKey { get; private set; }

    public Task<string> PublishAsync(string storageKey, CancellationToken cancellationToken)
    {
        PublishedKey = storageKey;
        return Task.FromResult(PublicUrl);
    }

    /// <summary>La URL pública de la copia de una factura para Zenvia.</summary>
    public const string InvoicePublicUrl = "https://assets-qep.example.co/invoices/abc.pdf";

    /// <summary>Los bytes de cada copia de factura publicada, en orden.</summary>
    public List<byte[]> PublishedInvoices { get; } = [];

    /// <summary>Si se pone, publicar la copia de la factura lanza esta falla (bucket público sin configurar, error de R2).</summary>
    public Exception? InvoicePublishFailure { get; set; }

    public Task<string> PublishInvoiceAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        if (InvoicePublishFailure is not null)
        {
            throw InvoicePublishFailure;
        }

        PublishedInvoices.Add(content.ToArray());
        return Task.FromResult(InvoicePublicUrl);
    }

    public Task<string> CreateDownloadUrlAsync(
        string storageKey, string downloadFileName, CancellationToken cancellationToken)
    {
        RequestedFileName = downloadFileName;
        return Task.FromResult(downloadUrl);
    }

    public List<string> DeletedKeys { get; } = [];

    public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        DeletedKeys.Add(storageKey);
        return Task.CompletedTask;
    }
}

/// <summary>Compone lo minimo que el mapeo necesita: estas pruebas verifican cuando se
/// regenera, no como se ve el documento -- eso lo cubre QuotationPdfDocumentMapperTests.</summary>
internal sealed class StubQuotationResponseComposer : IQuotationResponseComposer
{
    public Task<QuotationResponse> ComposeAsync(
        Guid tenantId, QuotationDto quotation, CancellationToken cancellationToken) =>
        Task.FromResult(new QuotationResponse(
            quotation.Id,
            quotation.QuotationNumber,
            quotation.ClientId,
            null,
            quotation.AdvisorId,
            null,
            null,
            quotation.Status,
            quotation.CreatedAt,
            quotation.ValidUntil,
            quotation.PaymentMethod,
            quotation.Currency,
            quotation.Subtotal,
            quotation.TaxPercentage,
            quotation.TaxAmount,
            quotation.DiscountAmount,
            quotation.Total,
            quotation.CustomerVatSurplus,
            quotation.RetentionAmount,
            quotation.NetTotal,
            quotation.Notes,
            [],
            quotation.BillingUsesBusinessName,
            quotation.BillingWithRetention,
            quotation.BillingVatSurplus,
            quotation.IsStorePickup,
            quotation.BillsToFinalConsumer,
            QuotationResponseComposer.ToFinalConsumerResponse(quotation.FinalConsumer),
            null,
            quotation.CreatedBy,
            quotation.UpdatedBy,
            quotation.UpdatedAt,
            quotation.SentAt,
            quotation.PdfFileId,
            quotation.CanBeSent,
            quotation.HasChangesSinceSent,
            quotation.CanBeConvertedToOrder,
            MinimumPurchaseOf(quotation),
            [],
            quotation.Version,
            quotation.GlobalScaleFloor,
            quotation.IsRetail,
            // El stub no mira el catalogo, asi que no puede resolver los pisos disponibles. El
            // composer real los llena; esto solo ejerce que el PDF se regenere.
            [],
            ShippingResponse.From(quotation.Shipping),
            quotation.FreightSubtotal,
            quotation.FreightTaxAmount,
            [],
            [],
            [],
            [],
            null,
            null,
            [],
            []));

    // The DTO no longer carries the minimum purchase (plan decision A13): the stub computes it the
    // way the real composer does, against the defaults a tenant without settings reads.
    private static QuotationMinimumPurchaseResponse MinimumPurchaseOf(QuotationDto quotation)
    {
        var minimum = QuotationMinimumPurchase.DescribeFor(
            quotation.Items.Sum(item => item.Quantity),
            quotation.Total,
            quotation.Currency,
            QuotationSettings.Default);

        return new QuotationMinimumPurchaseResponse(
            minimum.Met,
            minimum.Units,
            minimum.MinimumUnits,
            minimum.Currency,
            minimum.MinimumTotal,
            minimum.MissingUnits,
            minimum.MissingTotal);
    }
}

/// <summary>Settings held in memory; <see cref="QuotationSettings.Default"/> unless the test
/// gives others.</summary>
public sealed class FixedQuotationSettingsStore(QuotationSettings? settings = null) : IQuotationSettingsStore
{
    public QuotationSettings Settings { get; private set; } = settings ?? QuotationSettings.Default;

    public Task<QuotationSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Settings);

    public Task SaveAsync(Guid tenantId, QuotationSettings settings, CancellationToken cancellationToken)
    {
        Settings = settings;
        return Task.CompletedTask;
    }

    public Guid? FreightTaxRateId { get; set; }

    public Task<Guid?> GetFreightTaxRateIdAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(FreightTaxRateId);

    public Task SetFreightTaxRateIdAsync(Guid tenantId, Guid? taxRateId, CancellationToken cancellationToken)
    {
        FreightTaxRateId = taxRateId;
        return Task.CompletedTask;
    }

    /// <summary>Las tres activas, como un tenant que nunca las tocó (spec §4.4).</summary>
    public IReadOnlySet<FreightChargeMode> EnabledFreightChargeModes { get; set; } =
        new HashSet<FreightChargeMode>(Enum.GetValues<FreightChargeMode>());

    /// <summary>Cuántas veces se leyeron: un guardado que no cambia el modo no tiene por qué leerlas.</summary>
    public int FreightChargeModeReads { get; private set; }

    /// <summary>Sin por defecto, como un tenant que nunca lo eligió (spec §4.4.1).</summary>
    public FreightChargeMode? DefaultFreightChargeMode { get; set; }

    public Task<FreightChargeModeSettings> GetFreightChargeModesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        FreightChargeModeReads++;
        return Task.FromResult(new FreightChargeModeSettings(EnabledFreightChargeModes, DefaultFreightChargeMode));
    }

    public Task SetFreightChargeModesAsync(
        Guid tenantId, FreightChargeModeSettings settings, CancellationToken cancellationToken)
    {
        EnabledFreightChargeModes = settings.Enabled;
        DefaultFreightChargeMode = settings.Default;
        return Task.CompletedTask;
    }

    /// <summary>Los del owner, como un tenant que nunca los tocó (spec 2026-11-10 §6).</summary>
    public OrderSettings OrderSettings { get; set; } = OrderSettings.Default;

    public Task<OrderSettings> GetOrderSettingsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(OrderSettings);

    public Task SetOrderSettingsAsync(Guid tenantId, OrderSettings settings, CancellationToken cancellationToken)
    {
        OrderSettings = settings;
        return Task.CompletedTask;
    }
}

/// <summary>Los filtros con que se preguntó por pedidos o se leyó para exportarlos.</summary>
internal sealed record RecordedOrderExportSearch(
    Guid? ClientId,
    IReadOnlyCollection<Guid>? ClientIds,
    MemberId? AdvisorId,
    OrderStatus? Status,
    OrderPaymentStatus? PaymentStatus,
    DateOnly? OrderDateFrom,
    DateOnly? OrderDateTo,
    string? OrderNumber,
    OrderSource? Source = null,
    OrderFulfillmentStatus? FulfillmentStatus = null,
    bool? Invoiced = null);

/// <summary>Devuelve los pedidos sembrados y anota con que filtro se la llamo — lo que las pruebas
/// del listado de pedidos necesitan comprobar es el camino del handler, no la consulta SQL. Desde el
/// spec 2026-10-15 las filas son pedidos con sus propias líneas y partes, sin cotización al lado.</summary>
internal sealed class StubOrderListRepository(params Order[] rows) : IOrderRepository
{
    public Task<IReadOnlyList<Order>> ListByWholesaleBuyerAsync(Guid buyerTenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Order>>([.. rows.Where(order => order.BuyerTenantId == buyerTenantId)]);

    public IReadOnlyCollection<Guid>? LastClientIds { get; private set; }

    /// <summary>Los clientes con que se pidió el conteo de pedidos mayoristas sin aprobar.</summary>
    public IReadOnlyCollection<Guid>? LastAwaitingClientIds { get; private set; }

    /// <summary>El rango, ya en instantes, con que se pidió la última página del listado.</summary>
    public (DateOnly? From, DateOnly? To) LastSearchRange { get; private set; }

    public OrderSource? LastSource { get; private set; }

    public bool? LastWholesaleApproved { get; private set; }

    /// <summary>Lo que se agregó con <see cref="Add"/>: los pedidos que un caso de uso creó.</summary>
    public List<Order> Added { get; } = [];

    public OrderFulfillmentStatus? LastFulfillmentStatus { get; private set; }

    public bool? LastInvoiced { get; private set; }

    public int AnyCalls { get; private set; }

    public int ExportCalls { get; private set; }

    /// <summary>La clave con que se pidió cada lote, en orden (keyset, D8).</summary>
    public List<OrderExportCursor?> ExportCursors { get; } = [];

    public RecordedOrderExportSearch? LastExportSearch { get; private set; }

    /// <summary>Lo que los handlers escribieron en el historial del pedido.</summary>
    public List<OrderHistoryEntry> History { get; } = [];

    public Task<Order?> FindByQuotationIdAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult(rows.FirstOrDefault(row => row.QuotationId == quotationId));

    public Task<Order?> FindUntrackedByIdAsync(
        Guid tenantId, OrderId orderId, CancellationToken cancellationToken) =>
        Task.FromResult(rows.FirstOrDefault(row => row.Id == orderId));

    public Task<Order?> FindByIdAsync(
        Guid tenantId, OrderId orderId, CancellationToken cancellationToken)
    {
        IEnumerable<Order> candidates = _idReads.Count > 0 ? [_idReads.Dequeue()] : rows;
        return Task.FromResult(candidates.FirstOrDefault(row => row.Id == orderId));
    }

    public Task<Order?> FindByExternalKeyAsync(
        Guid tenantId, OrderSource source, string externalKey, CancellationToken cancellationToken) =>
        Task.FromResult(rows.FirstOrDefault(row => row.Source == source && row.ExternalKey == externalKey));

    public Task<int> CountBySourceSinceAsync(
        Guid tenantId, OrderSource source, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult(rows.Count(row => row.Source == source && row.ConvertedAt >= since));

    public Task<IReadOnlyDictionary<Guid, Order>> FindByQuotationIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, Order>>(
            rows
                .Where(row => row.QuotationId is { } quotationId && quotationIds.Contains(quotationId))
                .ToDictionary(row => row.QuotationId!.Value.Value, row => row));

    public Task<IReadOnlyDictionary<OrderId, string>> FindOrderNumbersAsync(
        Guid tenantId, IReadOnlyCollection<OrderId> orderIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyDictionary<OrderId, OrderNumberAndClient>> FindNumbersAndClientsAsync(
        Guid tenantId, IReadOnlyCollection<OrderId> orderIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<OrderId, OrderNumberAndClient>>(
            rows
                .Where(row => row.TenantId == tenantId && orderIds.Contains(row.Id))
                .ToDictionary(row => row.Id, row => new OrderNumberAndClient(row.OrderNumber, row.ClientId)));

    /// <summary>Cuántas veces se pidió el conteo por IP y con qué ids (spec 2026-12-05 §2.3: una vez por página).</summary>
    public List<IReadOnlyCollection<OrderId>> BrowserIpCountRequests { get; } = [];

    // Desde las filas sembradas, con la regla de la consulta real: mismo tenant y misma IP, fecha entre 30 días antes y la del
    // pedido, él incluido; un id sin IP no aparece.
    public Task<IReadOnlyDictionary<Guid, int>> CountByBrowserIpAsync(
        Guid tenantId, IReadOnlyCollection<OrderId> orderIds, CancellationToken cancellationToken)
    {
        BrowserIpCountRequests.Add(orderIds);
        return Task.FromResult<IReadOnlyDictionary<Guid, int>>(
            rows
                .Where(row => row.TenantId == tenantId && orderIds.Contains(row.Id) && row.BrowserIp is not null)
                .ToDictionary(
                    row => row.Id.Value,
                    row => rows.Count(other =>
                        other.TenantId == tenantId
                        && other.BrowserIp == row.BrowserIp
                        && other.OrderDate <= row.OrderDate
                        && other.OrderDate >= row.OrderDate.AddDays(-30))));
    }

    // Desde las filas sembradas, que sí traen líneas: la misma regla que la consulta real.
    public Task<IReadOnlySet<Guid>> FindIdsRequiringShippingAsync(
        Guid tenantId, IReadOnlyCollection<OrderId> orderIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(
            rows.Where(row => orderIds.Contains(row.Id) && row.RequiresShipping).Select(row => row.Id.Value).ToHashSet());

    public Task<(IReadOnlyList<Order> Items, int Total)> SearchAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        OrderStatus? status,
        OrderPaymentStatus? paymentStatus,
        OrderFulfillmentStatus? fulfillmentStatus,
        bool? invoiced,
        DateOnly? orderDateFrom,
        DateOnly? orderDateTo,
        string? orderNumber,
        OrderSource? source,
        bool? wholesaleApproved,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        LastWholesaleApproved = wholesaleApproved;
        LastClientIds = clientIds;
        LastSearchRange = (orderDateFrom, orderDateTo);
        LastSource = source;
        LastFulfillmentStatus = fulfillmentStatus;
        LastInvoiced = invoiced;
        return Task.FromResult<(IReadOnlyList<Order>, int)>((rows, rows.Length));
    }

    // Los filtros que no son el de estado son SQL y los cubre la integración; acá alcanza con la marca.
    public Task<int> CountAwaitingWholesaleApprovalAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        OrderPaymentStatus? paymentStatus,
        OrderFulfillmentStatus? fulfillmentStatus,
        bool? invoiced,
        DateOnly? orderDateFrom,
        DateOnly? orderDateTo,
        string? orderNumber,
        OrderSource? source,
        CancellationToken cancellationToken)
    {
        LastAwaitingClientIds = clientIds;
        return Task.FromResult(rows.Count(row => row.IsAwaitingWholesaleApproval));
    }

    public (Guid TenantId, Guid BuyerAccountId, int Page, int PageSize)? LastBuyerSearch { get; private set; }

    public Task<(IReadOnlyList<Order> Items, int Total)> SearchByBuyerAsync(
        Guid tenantId, Guid buyerAccountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        LastBuyerSearch = (tenantId, buyerAccountId, page, pageSize);
        var matching = rows
            .Where(row => row.TenantId == tenantId && row.BuyerAccountId == buyerAccountId)
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.OrderNumber, StringComparer.Ordinal)
            .ToList();
        IReadOnlyList<Order> items = matching.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult((items, matching.Count));
    }

    private readonly Queue<Order> _buyerReads = new();

    private readonly Queue<Order> _idReads = new();

    /// <summary>Como <see cref="QueueBuyerReads"/>, para <see cref="FindByIdAsync"/>.</summary>
    public void QueueIdReads(params Order[] instances)
    {
        foreach (var instance in instances)
        {
            _idReads.Enqueue(instance);
        }
    }

    /// <summary>Instancias que <see cref="FindByBuyerAsync"/> entrega en orden, una por llamada, antes de volver a las
    /// filas sembradas. Con dos, la relectura después de perder una carrera ve un agregado nuevo, como lo vería el
    /// repositorio real después de <c>DiscardPendingChanges</c>.</summary>
    public void QueueBuyerReads(params Order[] instances)
    {
        foreach (var instance in instances)
        {
            _buyerReads.Enqueue(instance);
        }
    }

    // Es SQL: lo cubre la integración (BuyerLoginOrderLinkApiTests).
    public Task<int> LinkStoreOrdersByBillingEmailAsync(
        Guid tenantId, Guid buyerAccountId, string normalizedEmail, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    // Spec 2026-12-05 §6: un UPDATE directo; lo cubre ExternalOrderServiceTests (integración).
    public Task<int> ClearBrowserIpAsync(
        Guid tenantId, OrderSource source, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void ForceBuyerAccountWrite(Order order) => throw new NotSupportedException();

    public Task<Order?> FindByBuyerAsync(
        Guid tenantId, Guid buyerAccountId, OrderId orderId, CancellationToken cancellationToken)
    {
        IEnumerable<Order> candidates = _buyerReads.Count > 0 ? [_buyerReads.Dequeue()] : rows;
        return Task.FromResult(candidates.FirstOrDefault(row =>
            row.TenantId == tenantId && row.BuyerAccountId == buyerAccountId && row.Id == orderId));
    }

    // Honra el contrato de `clientIds` (vacío = ninguna fila): es lo que hace que un CUC sin
    // cliente termine en "no hay pedidos". El resto de los filtros son SQL y los cubre integración.
    public Task<bool> AnyForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        OrderStatus? status,
        OrderPaymentStatus? paymentStatus,
        OrderFulfillmentStatus? fulfillmentStatus,
        bool? invoiced,
        DateOnly? orderDateFrom,
        DateOnly? orderDateTo,
        string? orderNumber,
        OrderSource? source,
        CancellationToken cancellationToken)
    {
        AnyCalls++;
        LastExportSearch = new RecordedOrderExportSearch(
            clientId, clientIds, advisorId, status, paymentStatus, orderDateFrom, orderDateTo, orderNumber, source,
            fulfillmentStatus, invoiced);
        return Task.FromResult(Matching(clientIds).Any());
    }

    public Task<IReadOnlyList<Order>> ListForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        OrderStatus? status,
        OrderPaymentStatus? paymentStatus,
        OrderFulfillmentStatus? fulfillmentStatus,
        bool? invoiced,
        DateOnly? orderDateFrom,
        DateOnly? orderDateTo,
        string? orderNumber,
        OrderSource? source,
        OrderExportCursor? after,
        int limit,
        CancellationToken cancellationToken)
    {
        ExportCalls++;
        ExportCursors.Add(after);
        LastExportSearch = new RecordedOrderExportSearch(
            clientId, clientIds, advisorId, status, paymentStatus, orderDateFrom, orderDateTo, orderNumber, source,
            fulfillmentStatus, invoiced);
        // Reproduce la forma del keyset en memoria, con comparación ordinal: alcanza para estas
        // pruebas unitarias, aunque el SQL real compara con la collation de la columna. El
        // keyset real contra Postgres lo prueba
        // OrdersCreatedOrLeavingTheFilterBetweenBatchesNeitherRepeatNorSkip.
        IReadOnlyList<Order> page = Matching(clientIds)
            .Where(row => after is null
                || row.OrderDate < after.OrderDate
                || (row.OrderDate == after.OrderDate && row.ConvertedAt < after.ConvertedAt)
                || (row.OrderDate == after.OrderDate
                    && row.ConvertedAt == after.ConvertedAt
                    && string.CompareOrdinal(row.OrderNumber, after.OrderNumber) < 0))
            .OrderByDescending(row => row.OrderDate)
            .ThenByDescending(row => row.ConvertedAt)
            .ThenByDescending(row => row.OrderNumber, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
        return Task.FromResult(page);
    }

    /// <summary>Con qué pedidos se pidieron comprobantes, en orden: una vez por lote, no por pedido
    /// (spec 2026-09-15, E6).</summary>
    public List<IReadOnlyCollection<OrderId>> PaymentProofRequests { get; } = [];

    // Los comprobantes que el dominio tiene cargados, en el orden en que se agregaron. El orden por
    // fecha de subida e id es SQL y lo prueba OrderExportApiTests contra Postgres.
    public Task<IReadOnlyDictionary<OrderId, IReadOnlyList<OrderExportPaymentProof>>> ListPaymentProofsForExportAsync(
        Guid tenantId,
        IReadOnlyCollection<OrderId> orderIds,
        CancellationToken cancellationToken)
    {
        PaymentProofRequests.Add(orderIds);
        return Task.FromResult<IReadOnlyDictionary<OrderId, IReadOnlyList<OrderExportPaymentProof>>>(
            rows
                .Where(row => orderIds.Contains(row.Id) && row.PaymentProofs.Count > 0)
                .ToDictionary(
                    row => row.Id,
                    row => (IReadOnlyList<OrderExportPaymentProof>)row.PaymentProofs
                        .Select(proof => new OrderExportPaymentProof(
                            proof.Id, proof.PublicStorageKey, proof.UploadedAt, proof.Amount, proof.PaidOn))
                        .ToArray()));
    }

    // Las líneas y las partes ya viven en el agregado sembrado: a diferencia del repositorio
    // real, acá no hace falta una consulta aparte.
    public Task<IReadOnlyDictionary<OrderId, IReadOnlyList<OrderItem>>> ListItemsForExportAsync(
        Guid tenantId, IReadOnlyCollection<OrderId> orderIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<OrderId, IReadOnlyList<OrderItem>>>(
            rows
                .Where(row => orderIds.Contains(row.Id) && row.Items.Count > 0)
                .ToDictionary(row => row.Id, row => (IReadOnlyList<OrderItem>)row.Items.ToArray()));

    public Task<IReadOnlyDictionary<OrderId, IReadOnlyList<OrderParty>>> ListPartiesForExportAsync(
        Guid tenantId, IReadOnlyCollection<OrderId> orderIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<OrderId, IReadOnlyList<OrderParty>>>(
            rows
                .Where(row => orderIds.Contains(row.Id) && row.Parties.Count > 0)
                .ToDictionary(row => row.Id, row => (IReadOnlyList<OrderParty>)row.Parties.ToArray()));

    public Task<IReadOnlyList<OrderHistoryEntry>> ListHistoryAsync(
        Guid tenantId, OrderId orderId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OrderHistoryEntry>>(
            History.Where(entry => entry.OrderId == orderId).OrderByDescending(entry => entry.EventAt).ToArray());

    private IEnumerable<Order> Matching(IReadOnlyCollection<Guid>? clientIds) =>
        clientIds is null ? rows : rows.Where(row => clientIds.Contains(row.ClientId));

    /// <summary>Si <see cref="ListPaymentProofFilesInUseAsync"/> responde que todo archivo preguntado ya se usa (revisión final, I2).</summary>
    public bool PaymentProofFileInUse { get; set; }

    /// <summary>Cada archivo por el que se preguntó si ya se usa, con el comprobante excluido.</summary>
    public List<(Guid FileId, OrderPaymentProofId? ExceptProofId)> PaymentProofFileQuestions { get; } = [];

    /// <summary>Cuántas veces se preguntó: la razón del lote es que sea una sola.</summary>
    public int PaymentProofFileBatches { get; private set; }

    public Task<IReadOnlySet<Guid>> ListPaymentProofFilesInUseAsync(
        IReadOnlyCollection<Guid> fileIds, OrderPaymentProofId? exceptProofId, CancellationToken cancellationToken)
    {
        PaymentProofFileBatches++;
        PaymentProofFileQuestions.AddRange(fileIds.Select(fileId => (fileId, exceptProofId)));
        return Task.FromResult<IReadOnlySet<Guid>>(PaymentProofFileInUse ? fileIds.ToHashSet() : new HashSet<Guid>());
    }

    public void Add(Order order) => Added.Add(order);

    public void AddHistoryEntry(OrderHistoryEntry entry) => History.Add(entry);
}

/// <summary>
/// El publicador de comprobantes (spec 2026-09-15): anota qué se publicó y qué se borró, y con qué
/// token. La clave sale del id del archivo para que la prueba la pueda predecir; la real es
/// aleatoria. Con <c>enabled</c> en false se porta como la opción apagada.
/// </summary>
internal sealed class RecordingPaymentProofPublisher(bool enabled = true) : IPaymentProofPublisher
{
    public const string BaseUrl = "https://assets-qep.example.co";

    private int _publishCalls;

    /// <summary>La llamada a <see cref="PublishAsync"/> (desde 1) que falla; null si ninguna.</summary>
    public int? FailingPublishCall { get; set; }

    /// <summary>La clave cuyo borrado falla, para probar que el rollback sigue con las demás.</summary>
    public string? FailingDeleteKey { get; set; }

    public List<string> PublishedKeys { get; } = [];

    public List<string> DeletedKeys { get; } = [];

    public List<CancellationToken> DeleteTokens { get; } = [];

    public static string KeyFor(Guid fileId) => $"payment-proofs/{fileId:N}.pdf";

    public Task<string?> PublishAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken)
    {
        _publishCalls++;
        if (_publishCalls == FailingPublishCall)
        {
            return Task.FromException<string?>(new InvalidOperationException("Simulated copy failure."));
        }

        if (!enabled)
        {
            return Task.FromResult<string?>(null);
        }

        var key = KeyFor(fileId);
        PublishedKeys.Add(key);
        return Task.FromResult<string?>(key);
    }

    public Task DeleteAsync(string publicKey, CancellationToken cancellationToken)
    {
        DeleteTokens.Add(cancellationToken);
        if (publicKey == FailingDeleteKey)
        {
            return Task.FromException(new InvalidOperationException("Simulated delete failure."));
        }

        DeletedKeys.Add(publicKey);
        return Task.CompletedTask;
    }

    public string? UrlFor(string publicKey) => enabled ? $"{BaseUrl}/{publicKey}" : null;
}

/// <summary>Dobles del Excel de pedidos con ERP (ajuste 2026-09-20): producto, empresa y ciudad de
/// una parte, resueltos en lote como los reales, pero desde un diccionario sembrado a mano.</summary>
internal sealed class StubQuotationProductLookup(
    IReadOnlyDictionary<Guid, QuotationVariantRef> products) : IQuotationProductLookup
{
    public int FindManyCalls { get; private set; }

    public IReadOnlyCollection<Guid> LastRequestedIds { get; private set; } = [];

    public Guid? LastTenantId { get; private set; }

    public Task<IReadOnlyDictionary<Guid, QuotationVariantRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        FindManyCalls++;
        LastRequestedIds = productIds;
        LastTenantId = tenantId;
        return Task.FromResult<IReadOnlyDictionary<Guid, QuotationVariantRef>>(
            productIds.Where(products.ContainsKey).Distinct().ToDictionary(id => id, id => products[id]));
    }
}

/// <summary>El disponible sembrado a mano, por variante: devuelve sólo lo pedido. <c>null</c> es el tenant que no lleva
/// inventario.</summary>
internal sealed class StubOrderAvailableQuantityLookup(
    IReadOnlyDictionary<Guid, decimal>? available) : IOrderAvailableQuantityLookup
{
    public Task<IReadOnlyDictionary<Guid, decimal>?> FindAvailableAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, decimal>?>(
            available is null
                ? null
                : variantIds.Where(available.ContainsKey).Distinct().ToDictionary(id => id, id => available[id]));
}

internal sealed class StubQuotationCompanyLookup(
    IReadOnlyDictionary<Guid, QuotationCompanyRef> companies) : IQuotationCompanyLookup
{
    // Counts lookups so a test can assert that a pending account (preview only) does not query Companies.
    public int FindCalls { get; private set; }

    public Task<QuotationCompanyRef?> FindAsync(
        Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(companies.GetValueOrDefault(companyId));
    }
}

/// <summary>Las cuentas de comprador que existen (spec 2026-11-15 §4); cualquier otra se responde como borrada. Cuenta
/// las búsquedas por id para que una prueba afirme que un pedido sin cuenta no consulta a Buyers.</summary>
internal sealed class StubQuotationBuyerAccountLookup(params QuotationBuyerAccountRef[] accounts) : IQuotationBuyerAccountLookup
{
    public int FindCalls { get; private set; }

    public Task<QuotationBuyerAccountRef?> FindAsync(Guid accountId, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(accounts.FirstOrDefault(account => account.Id == accountId));
    }

    public Task<QuotationBuyerAccountRef?> FindVerifiedByEmailAsync(string email, CancellationToken cancellationToken) =>
        Task.FromResult(accounts.FirstOrDefault(
            account => string.Equals(account.Email, email.Trim(), StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Los nombres del DANE en <paramref name="cityNames"/> y los de Coordinadora en
/// <paramref name="coordinadoraNames"/>: dos diccionarios porque son dos datos distintos, y una
/// ciudad puede tener el primero sin el segundo. Los departamentos, por id, en
/// <paramref name="departmentNames"/>.</summary>
internal sealed class StubQuotationGeographyLookup(
    IReadOnlyDictionary<Guid, string> cityNames,
    IReadOnlyDictionary<Guid, string>? coordinadoraNames = null,
    IReadOnlyDictionary<Guid, string>? departmentNames = null,
    IReadOnlyDictionary<Guid, QuotationRegionRef>? regions = null) : IQuotationGeographyLookup
{
    private readonly IReadOnlyDictionary<Guid, QuotationRegionRef> _regions =
        regions ?? new Dictionary<Guid, QuotationRegionRef>();

    /// <summary>Cuántas veces se pidieron regiones: una por lote es la aserción.</summary>
    public int FindRegionsCalls { get; private set; }

    private readonly IReadOnlyDictionary<Guid, string> _coordinadoraNames =
        coordinadoraNames ?? new Dictionary<Guid, string>();

    private readonly IReadOnlyDictionary<Guid, string> _departmentNames =
        departmentNames ?? new Dictionary<Guid, string>();

    /// <summary>Cuántas veces se pidieron nombres de departamento: uno por lote es la aserción.</summary>
    public int FindDepartmentNamesCalls { get; private set; }

    public IReadOnlyCollection<Guid> LastDepartmentRequestedIds { get; private set; } = [];

    public Task<IReadOnlyDictionary<Guid, string>> FindDepartmentNamesAsync(
        IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken)
    {
        FindDepartmentNamesCalls++;
        LastDepartmentRequestedIds = departmentIds;
        return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            departmentIds.Where(_departmentNames.ContainsKey).Distinct().ToDictionary(id => id, id => _departmentNames[id]));
    }

    /// <summary>Cuántas veces se pidieron nombres de Coordinadora: uno por lote es la aserción.</summary>
    public int FindCoordinadoraCityNamesCalls { get; private set; }

    public IReadOnlyCollection<Guid> LastCoordinadoraRequestedIds { get; private set; } = [];

    /// <summary>Cuántas veces se pidieron nombres de ciudad: uno por lote es la aserción.</summary>
    public int FindCityNamesCalls { get; private set; }

    public IReadOnlyCollection<Guid> LastCityRequestedIds { get; private set; } = [];

    public Task<IReadOnlyDictionary<Guid, string>> FindCityNamesAsync(
        IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken)
    {
        FindCityNamesCalls++;
        LastCityRequestedIds = cityIds;
        return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            cityIds.Where(cityNames.ContainsKey).Distinct().ToDictionary(id => id, id => cityNames[id]));
    }

    public Task<IReadOnlyDictionary<Guid, string>> FindCoordinadoraCityNamesAsync(
        IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken)
    {
        FindCoordinadoraCityNamesCalls++;
        LastCoordinadoraRequestedIds = cityIds;
        return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            cityIds.Where(_coordinadoraNames.ContainsKey).Distinct().ToDictionary(id => id, id => _coordinadoraNames[id]));
    }

    /// <summary>La referencia de municipio sale del nombre del DANE; el departamento no le importa a ninguna prueba
    /// unitaria, así que va con el id vacío y el mismo nombre.</summary>
    public Task<IReadOnlyDictionary<Guid, QuotationRegionRef>> FindRegionsAsync(
        IReadOnlyCollection<Guid> regionIds, CancellationToken cancellationToken)
    {
        FindRegionsCalls++;
        return Task.FromResult<IReadOnlyDictionary<Guid, QuotationRegionRef>>(
            regionIds.Where(_regions.ContainsKey).Distinct().ToDictionary(id => id, id => _regions[id]));
    }

    public Task<IReadOnlyDictionary<Guid, QuotationCityRef>> FindCitiesAsync(
        IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, QuotationCityRef>>(
            cityIds.Where(cityNames.ContainsKey).Distinct()
                .ToDictionary(id => id, id => new QuotationCityRef(id, cityNames[id], Guid.Empty, cityNames[id])));
}

/// <summary>El puerto de módulos con una respuesta fija; <c>null</c> = tenant simulado por el stub
/// (spec 2026-10-07), que no se bloquea. Es el default de los constructores de prueba para que los
/// casos que no son sobre módulos no cambien de significado. Cuenta las consultas para que una
/// prueba de guard pueda afirmar que el puerto sí se consultó (un 403 por otra vía no la engaña).
/// Cada propiedad estática devuelve una instancia nueva: el contador no se comparte entre pruebas.</summary>
internal sealed class FixedTenantModules(TenantModuleSet? set) : ITenantModules
{
    public static FixedTenantModules Simulated => new(null);

    /// <summary>Un tenant con Proyectos prendido y el módulo de tareas (<c>support</c>) apagado.</summary>
    public static FixedTenantModules WithoutSupport => new(
        TenantModuleSet.FromStored(TenantModuleKeys.All.Except([TenantModuleKeys.Support])));

    public static FixedTenantModules WithoutOrders => new(
        TenantModuleSet.FromStored(TenantModuleKeys.All.Except([TenantModuleKeys.Orders])));

    /// <summary>Un tenant que sólo vende por pedidos: cotizaciones oculta, pedidos prendido.</summary>
    public static FixedTenantModules WithoutQuotations => new(
        TenantModuleSet.FromStored(TenantModuleKeys.All.Except([TenantModuleKeys.Quotations])));

    public static FixedTenantModules WithoutQuotationsNorOrders => new(
        TenantModuleSet.FromStored(TenantModuleKeys.All.Except([TenantModuleKeys.Quotations, TenantModuleKeys.Orders])));

    public int FindCalls { get; private set; }

    public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(set);
    }
}

/// <summary>Pedidos para los handlers (spec 2026-10-15): un pedido manual, sin cotización, con una
/// línea de 119.000 con el IVA adentro. Es lo que necesita casi toda prueba de un caso de uso de
/// pedidos; la que mira la relación con la cotización usa <see cref="Order.FromQuotation"/>.</summary>
internal static class OrderBuilders
{
    public static readonly QuotationBillingAccount BillingAccount = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "7542",
        Currency = "COP",
        Country = "CO",
    };

    public static Order Pending(
        Guid tenantId,
        MemberId advisorId,
        DateTimeOffset now,
        Guid? clientId = null,
        IReadOnlyCollection<OrderPaymentProofInput>? proofs = null,
        string orderNumber = "PED-2026-0001",
        QuotationParties? parties = null,
        ShippingDetails? shipping = null) =>
        Order.CreateManual(
            OrderId.New(),
            tenantId,
            orderNumber,
            new OrderHeader(clientId ?? Guid.CreateVersion7(), advisorId, "COP", null, IsRetail: false, null, false, []),
            parties ?? QuotationParties.Empty,
            BillingAccount,
            shipping ?? ShippingDetails.None,
            [new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 119_000m, 0m, 19)],
            notes: null,
            advisorId,
            proofs ?? [],
            now,
            orderDate: DateOnly.FromDateTime(now.UtcDateTime));

    // Un pedido guardado antes del tope: Preview no lo exige, y es la única forma de armar el agregado sobre el
    // límite sin pasar por CreateManual (que ya lo rechaza).
    public static Order SpanishFinalConsumerOverTheLimit(Guid tenantId, MemberId advisorId, DateTimeOffset now) =>
        Order.Preview(
            OrderId.New(), tenantId, "PED-2026-0001",
            new OrderHeader(Guid.CreateVersion7(), advisorId, "EUR", null, IsRetail: false, null, false, []),
            QuotationParties.Empty with { BillsToFinalConsumer = true },
            BillingAccount with { Currency = "EUR", Country = "ES" },
            ShippingDetails.None,
            [new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 500m, 0m, 0)],
            null, advisorId, [new OrderPaymentProofInput(Guid.CreateVersion7(), 1_000m)], now,
            orderDate: DateOnly.FromDateTime(now.UtcDateTime));
}

internal sealed record StockEventRecord(string Name, long Version, string? Origin, bool IsPrepared, int Lines)
{
    public static StockEventRecord Of(string name, Order order, string? origin) =>
        new(name, order.Version, origin, order.IsPrepared, order.Items.Count);
}

/// <summary>Spec 2026-10-13 §4.5: anota qué eventos del ciclo pidió el handler, sin outbox.</summary>
internal sealed class RecordingQuotationLifecycleEventPublisher : IQuotationLifecycleEventPublisher
{
    public List<(string Event, Guid QuotationId, decimal Total, string Currency)> Published { get; } = [];

    public void PublishSent(Quotation quotation, DateTimeOffset occurredAt) =>
        Published.Add(("sent", quotation.Id.Value, quotation.Total, quotation.Currency));

    public void PublishConverted(Quotation quotation, Order order, DateTimeOffset occurredAt) =>
        Published.Add(("converted", quotation.Id.Value, quotation.Total, quotation.Currency));

    public void PublishOrderCreated(Order order, DateTimeOffset occurredAt) =>
        Published.Add(("order.created", order.Id.Value, order.Total, order.Currency));

    // El pedido puede no tener cotización (spec 2026-10-15): la clave es el pedido.
    public List<(Guid OrderId, bool FromPlatform)> Cancelled { get; } = [];

    /// <summary>Los eventos de inventario (edited, prepared, unprepared, archived, unarchived), con lo que el pedido decía al
    /// publicarlos: la versión que dejó la mutación y las marcas. Aparte de <see cref="Published"/> para no mover las pruebas
    /// que ya cuentan esa lista.</summary>
    public List<StockEventRecord> StockEvents { get; } = [];

    public void PublishOrderEdited(Order order, DateTimeOffset occurredAt) =>
        StockEvents.Add(StockEventRecord.Of("edited", order, null));

    public void PublishOrderPrepared(Order order, string origin, DateTimeOffset occurredAt) =>
        StockEvents.Add(StockEventRecord.Of("prepared", order, origin));

    public void PublishOrderUnprepared(Order order, DateTimeOffset occurredAt) =>
        StockEvents.Add(StockEventRecord.Of("unprepared", order, null));

    public void PublishOrderArchived(Order order, DateTimeOffset occurredAt) =>
        StockEvents.Add(StockEventRecord.Of("archived", order, null));

    public void PublishOrderUnarchived(Order order, DateTimeOffset occurredAt) =>
        StockEvents.Add(StockEventRecord.Of("unarchived", order, null));

    /// <summary>Los «Pasar a precio» publicados: la cotización y quién la pasó.</summary>
    public List<(Guid QuotationId, Guid SubmittedBy)> ProjectScopeSubmissions { get; } = [];

    public void PublishProjectScopeSubmitted(Quotation quotation, MemberId submittedBy, DateTimeOffset occurredAt) =>
        ProjectScopeSubmissions.Add((quotation.Id.Value, submittedBy.Value));

    /// <summary>Los eventos de la tarea de estimación publicados (<c>estimation-started</c> y <c>returned-to-estimation</c>), con la
    /// cotización y la tarea que decía en ese momento.</summary>
    public List<(string Event, Guid QuotationId, Guid? EstimationTaskId)> ProjectEstimationTaskEvents { get; } = [];

    public void PublishProjectEstimationStarted(Quotation quotation, DateTimeOffset occurredAt) =>
        ProjectEstimationTaskEvents.Add(("estimation-started", quotation.Id.Value, quotation.ProjectEstimationTaskId));

    public void PublishProjectReturnedToEstimation(Quotation quotation, DateTimeOffset occurredAt) =>
        ProjectEstimationTaskEvents.Add(("returned-to-estimation", quotation.Id.Value, quotation.ProjectEstimationTaskId));

    /// <summary>Las aprobaciones a mano publicadas: la cotización y el total del documento aprobado.</summary>
    public List<(Guid QuotationId, decimal Total, string Currency)> ProjectApprovals { get; } = [];

    public void PublishProjectApproved(Quotation quotation, DateTimeOffset occurredAt) =>
        ProjectApprovals.Add((quotation.Id.Value, quotation.Total, quotation.Currency));

    /// <summary>Las respuestas del cliente publicadas (spec 792): la cotización y qué contestó.</summary>
    public List<(Guid QuotationId, ProjectClientAnswer? Answer)> ProjectClientResponses { get; } = [];

    public void PublishProjectClientResponded(Quotation quotation, DateTimeOffset occurredAt) =>
        ProjectClientResponses.Add((quotation.Id.Value, quotation.ProjectClientResponse?.Answer));

    /// <summary>Las cotizaciones eliminadas que se publicaron (<c>quotations.quotation.deleted.v1</c>), por id.</summary>
    public List<Guid> Deleted { get; } = [];

    public void PublishDeleted(Quotation quotation, DateTimeOffset occurredAt) =>
        Deleted.Add(quotation.Id.Value);

    public void PublishOrderCancelled(Order order, bool fromPlatform, DateTimeOffset occurredAt)
    {
        Published.Add(("cancelled", order.Id.Value, 0m, string.Empty));
        Cancelled.Add((order.Id.Value, fromPlatform));
    }

    /// <summary>Los pedidos eliminados que se publicaron (<c>quotations.order.deleted.v1</c>), por id.</summary>
    public List<Guid> DeletedOrders { get; } = [];

    public void PublishOrderDeleted(Order order, DateTimeOffset occurredAt) =>
        DeletedOrders.Add(order.Id.Value);

    public void PublishShippingPartyChanged(Order order, DateTimeOffset occurredAt) =>
        Published.Add(("order.shipping_party_changed", order.Id.Value, order.Total, order.Currency));

    /// <summary>Los avisos del seguimiento (spec 796), con el líder que tenía la cotización al publicarlos.</summary>
    public List<(ProjectFollowUpNotice Notice, Guid QuotationId, Guid LinkId, MemberId LeadId)> FollowUps { get; } = [];

    public void PublishProjectAwaitingReply(
        Quotation quotation, Guid linkId, DateTimeOffset sentAt, DateTimeOffset occurredAt) =>
        FollowUps.Add((ProjectFollowUpNotice.AwaitingReply, quotation.Id.Value, linkId, quotation.AdvisorId));

    public void PublishProjectExpiring(Quotation quotation, Guid linkId, DateTimeOffset occurredAt) =>
        FollowUps.Add((ProjectFollowUpNotice.Expiring, quotation.Id.Value, linkId, quotation.AdvisorId));

    /// <summary>Las líneas de cada aprobación, tal como las arma el contrato del evento.</summary>
    public List<IReadOnlyList<WholesaleApprovedLineData>> WholesaleApproved { get; } = [];

    public List<(Guid OrderId, bool ByBuyer)> WholesaleCancelled { get; } = [];

    public void PublishWholesaleApproved(Order order, DateTimeOffset occurredAt)
    {
        Published.Add(("wholesale.approved", order.Id.Value, order.Total, order.Currency));
        WholesaleApproved.Add(WholesaleOrderEvents.ApprovedLines(order));
    }

    public void PublishWholesaleCancelled(Order order, bool byBuyer, DateTimeOffset occurredAt)
    {
        Published.Add(("wholesale.cancelled", order.Id.Value, 0m, string.Empty));
        WholesaleCancelled.Add((order.Id.Value, byBuyer));
    }
}

/// <summary>Las transportadoras sembradas, y cuántas veces se buscó una: <c>ShippingResolver</c> no
/// tiene que leer el repositorio cuando la transportadora no cambió.</summary>
internal sealed class StubCarrierRepository(params Carrier[] carriers) : ICarrierRepository
{
    public int FindCalls { get; private set; }

    public Task<IReadOnlyList<Carrier>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Carrier>>(
            carriers.Where(carrier => carrier.TenantId == tenantId).OrderBy(carrier => carrier.SortOrder).ToArray());

    public Task<Carrier?> FindAsync(Guid tenantId, CarrierId id, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(carriers.FirstOrDefault(carrier => carrier.TenantId == tenantId && carrier.Id == id));
    }

    public void Add(Carrier carrier) => throw new NotSupportedException();
}

/// <summary>Una tasa de Catalog en memoria. Con <paramref name="failIfCalled"/> la lectura hace fallar la
/// prueba: así se comprueba que un guardado sin cambios en el envío no vuelve a leer la tasa.</summary>
internal sealed class StubQuotationTaxRateLookup(QuotationTaxRateRef? rate, bool failIfCalled = false)
    : IQuotationTaxRateLookup
{
    public Task<QuotationTaxRateRef?> FindAsync(Guid tenantId, Guid taxRateId, CancellationToken cancellationToken)
    {
        if (failIfCalled)
        {
            throw new InvalidOperationException("The tax rate lookup must not be called.");
        }

        return Task.FromResult(rate is not null && rate.Id == taxRateId ? rate : null);
    }
}

/// <summary>El catálogo con precio, sembrado a mano. Mismo cuerpo que el privado de
/// <c>OrderPricingRecalculationTests</c>, que se queda donde está.</summary>
internal sealed class StubQuotationProductPricingLookup(params QuotationVariantPricingRef[] products)
    : IQuotationProductPricingLookup
{
    private readonly Dictionary<Guid, QuotationVariantPricingRef> _products = products.ToDictionary(product => product.VariantId);

    public Task<QuotationVariantPricingRef?> FindVariantAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(_products.GetValueOrDefault(productId));

    public Task<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>>(
            productIds.Where(_products.ContainsKey).ToDictionary(id => id, id => _products[id]));
}

/// <summary>El consecutivo en memoria: 1, 2, 3… <see cref="Calls"/> dice cuántos números se gastaron.</summary>
internal sealed class SequentialQuotationNumberGenerator : IQuotationNumberGenerator
{
    private long _next;

    public int Calls { get; private set; }

    public Task<long> NextAsync(Guid tenantId, int year, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(++_next);
    }
}

internal sealed class DefaultNumberingFormats : IDocumentNumberingFormatLookup
{
    public Task<DocumentNumberFormat> GetAsync(
        Guid tenantId, DocumentNumberType documentType, CancellationToken cancellationToken) =>
        Task.FromResult(DocumentNumberFormat.DefaultFor(documentType));
}

/// <summary>
/// El formato regional del tenant, mutable entre dos llamados de la misma prueba: así se simula que el
/// tenant cambió de formato entre dos exportaciones (spec 2026-10-23, D-R3). Por defecto, el colombiano.
/// <see cref="Regional"/> en null simula un tenant sin fila. Los demás miembros no se ejercen acá.
/// </summary>
internal sealed class StubTenantDirectory : ITenantDirectory
{
    public TenantRegionalSettings? Regional { get; set; } =
        new("America/Bogota", "dd/MM/yyyy", "COP", TenantNumberFormats.CommaDecimal);

    public static StubTenantDirectory WithNumberFormat(string numberFormat) =>
        new() { Regional = new("America/Bogota", "dd/MM/yyyy", "COP", numberFormat) };

    /// <summary>Cuántas veces se leyó la configuración regional del tenant.</summary>
    public int RegionalCalls { get; private set; }

    /// <summary>Si se pone, la lectura regional lanza esta falla (después de contarse).</summary>
    public Exception? RegionalFailure { get; set; }

    public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(
        TenantId tenantId, CancellationToken cancellationToken)
    {
        RegionalCalls++;
        if (RegionalFailure is not null)
        {
            throw RegionalFailure;
        }

        return Task.FromResult(Regional);
    }

    public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    /// <summary>El nombre visible de cualquier tenant por el que se pregunte (el distribuidor de un pedido mayorista).</summary>
    public string? DisplayName { get; set; }

    public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(DisplayName);

    public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(null);

    public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<TenantStatus?>(null);
}

/// <summary>La regla de redondeo del tenant, fija por prueba: la moneda que no se configura usa el valor por defecto
/// de su catálogo, como el lector real (spec 2026-10-27).</summary>
public sealed class FixedTenantPriceRounding(params (string Currency, PriceRounding Rule)[] rules) : ITenantPriceRounding
{
    public Task<PriceRounding> GetAsync(Guid tenantId, string currency, CancellationToken cancellationToken) =>
        Task.FromResult(
            rules.Any(rule => rule.Currency == currency)
                ? rules.First(rule => rule.Currency == currency).Rule
                : PriceRoundingDefaults.For(currency));

    public async Task<IReadOnlyDictionary<string, PriceRounding>> GetAllAsync(
        Guid tenantId, CancellationToken cancellationToken)
    {
        var all = new Dictionary<string, PriceRounding>();
        foreach (var currency in Currencies.All)
        {
            all[currency.Code] = await GetAsync(tenantId, currency.Code, cancellationToken);
        }

        return all;
    }
}

/// <summary>El catálogo de tasas de retención y las asignadas a cada cliente, en memoria. Las fotos salen tal cual:
/// la resolución de la UVT es del adaptador y se prueba en Bootstrapper.</summary>
internal sealed class StubQuotationWithholdingLookup : IQuotationWithholdingLookup
{
    private readonly Dictionary<Guid, WithholdingRateCandidate> _catalog = [];
    private readonly Dictionary<Guid, IReadOnlyList<Guid>> _customerRates = [];

    /// <summary>Las fechas con que se preguntó, para probar qué fecha del documento llega.</summary>
    public List<DateOnly> RequestedDates { get; } = [];

    public StubQuotationWithholdingLookup WithRate(WithholdingRate rate, bool isActive = true, bool withholds = true)
    {
        _catalog[rate.TaxRateId] = new WithholdingRateCandidate(rate, isActive, withholds);
        return this;
    }

    public StubQuotationWithholdingLookup WithCustomer(Guid customerId, params WithholdingRate[] rates)
    {
        foreach (var rate in rates)
        {
            WithRate(rate);
        }

        _customerRates[customerId] = [.. rates.Select(rate => rate.TaxRateId)];
        return this;
    }

    public Task<IReadOnlyList<WithholdingRate>> ForCustomerAsync(
        Guid tenantId, Guid customerId, string? country, DateOnly documentDate, CancellationToken cancellationToken)
    {
        RequestedDates.Add(documentDate);
        IReadOnlyList<WithholdingRate> rates = [.. _customerRates.GetValueOrDefault(customerId, [])
            .Select(id => _catalog[id].Rate)
            .Where(rate => country is null || string.Equals(rate.Country, country, StringComparison.OrdinalIgnoreCase))];
        return Task.FromResult(rates);
    }

    private Dictionary<string, TaxUnitPhoto>? _taxUnits;

    /// <summary>Las veces que se pidió la UVT vigente (spec retenciones por UVT §5.4), con sus países.</summary>
    public List<IReadOnlyCollection<string>> TaxUnitRequests { get; } = [];

    /// <summary>La UVT vigente de un país para el refresco. Sin ninguna fijada, el refresco devuelve la que traen las tasas
    /// del catálogo de este stub: lo mismo que se congeló, así las pruebas que no miran el refresco no lo notan.</summary>
    public StubQuotationWithholdingLookup WithTaxUnit(string country, decimal value, int year)
    {
        _taxUnits ??= [];
        _taxUnits[country] = new TaxUnitPhoto(value, year);
        return this;
    }

    public Task<IReadOnlyDictionary<string, TaxUnitPhoto>> TaxUnitsAsync(
        IReadOnlyCollection<string> countries, DateOnly documentDate, CancellationToken cancellationToken)
    {
        TaxUnitRequests.Add(countries);
        var source = _taxUnits ?? _catalog.Values
            .Select(candidate => candidate.Rate)
            .Where(rate => rate.TaxUnitValue is not null)
            .GroupBy(rate => rate.Country, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => new TaxUnitPhoto(group.First().TaxUnitValue!.Value, group.First().TaxUnitYear ?? documentDate.Year));
        IReadOnlyDictionary<string, TaxUnitPhoto> found = source
            .Where(entry => countries.Contains(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value);
        return Task.FromResult(found);
    }

    public Task<IReadOnlyDictionary<Guid, WithholdingRateCandidate>> ForRatesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taxRateIds, DateOnly documentDate, CancellationToken cancellationToken)
    {
        RequestedDates.Add(documentDate);
        IReadOnlyDictionary<Guid, WithholdingRateCandidate> found = _catalog
            .Where(entry => taxRateIds.Contains(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value);
        return Task.FromResult(found);
    }

    private readonly List<(Guid CompanyId, WithholdingRate Rate)> _companyRates = [];
    private readonly HashSet<(Guid CustomerId, string Type, Guid CityId)> _agents = [];

    /// <summary>Una tasa municipal asignada a la empresa; también entra al catálogo, como en la base.</summary>
    public StubQuotationWithholdingLookup WithCompanyRate(Guid companyId, WithholdingRate rate)
    {
        WithRate(rate);
        _companyRates.Add((companyId, rate));
        return this;
    }

    /// <summary>El cliente es agente retenedor de ese tipo en ese municipio.</summary>
    public StubQuotationWithholdingLookup WithAgent(Guid customerId, string type, Guid cityId)
    {
        _agents.Add((customerId, type, cityId));
        return this;
    }

    public Task<IReadOnlyList<WithholdingRate>> ForCompanyMunicipalAsync(
        Guid tenantId, Guid companyId, string country, Guid cityId, DateOnly documentDate, CancellationToken cancellationToken)
    {
        RequestedDates.Add(documentDate);
        IReadOnlyList<WithholdingRate> rates = [.. _companyRates
            .Where(entry => entry.CompanyId == companyId
                && entry.Rate.CityId == cityId
                && string.Equals(entry.Rate.Country, country, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Rate)];
        return Task.FromResult(rates);
    }

    public Task<bool> IsWithholdingAgentAsync(
        Guid tenantId, Guid customerId, string country, string type, Guid cityId, CancellationToken cancellationToken) =>
        Task.FromResult(_agents.Contains((customerId, type, cityId)));
}

/// <summary>El costo de catálogo (spec costo de producto §4.3): devuelve lo que se le da y anota cada consulta, para
/// verificar qué variantes y en qué moneda pide el handler, o que no pide nada.</summary>
internal sealed class RecordingOrderVariantCostLookup(IReadOnlyDictionary<Guid, decimal>? costs = null)
    : IOrderVariantCostLookup
{
    public List<(Guid TenantId, string Currency, IReadOnlyCollection<Guid> VariantIds)> Calls { get; } = [];

    public Task<IReadOnlyDictionary<Guid, decimal>> FindAsync(
        Guid tenantId, string currency, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        Calls.Add((tenantId, currency, variantIds.ToArray()));
        IReadOnlyDictionary<Guid, decimal> found = (costs ?? new Dictionary<Guid, decimal>())
            .Where(pair => variantIds.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        return Task.FromResult(found);
    }
}

/// <summary>Los miembros elegibles de Proyectos (spec 2026-12-19): devuelve sólo los pedidos que están sembrados, como el adaptador
/// real, que deja fuera a la suspendida, a la de otro tenant, a la que no existe y a la que no puede trabajar en proyectos.</summary>
internal sealed class StubQuotationProjectMembers(params Guid[] eligible) : IQuotationProjectMembers
{
    public Task<IReadOnlySet<Guid>> FindEligibleAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(memberIds.Where(eligible.Contains).ToHashSet());
}

/// <summary>Un rol de la configuración con su tarifa en pesos y, si se da, en dólares: la cifra de cada moneda es distinta a propósito.</summary>
internal static class RoleFacts
{
    public static ProjectRoleFacts Of(Guid id, string name, decimal pesos, bool archived, int position, decimal? dollars = null) =>
        new(
            id,
            name,
            dollars is { } usd
                ? new Dictionary<string, decimal> { ["COP"] = pesos, ["USD"] = usd }
                : new Dictionary<string, decimal> { ["COP"] = pesos },
            archived,
            position);
}

/// <summary>Los roles y tarifas de la configuración de Proyectos, en el orden dado (su posición).</summary>
internal sealed class StubProjectRoleDirectory(params ProjectRoleFacts[] roles) : IProjectRoleDirectory
{
    public Task<IReadOnlyList<ProjectRoleFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectRoleFacts>>(roles);
}

/// <summary>El proyecto que nació de cada cotización (tarjeta 575, D-3), por cotización; vacío = ninguna tiene proyecto.</summary>
internal sealed class StubQuotationProjectLookup(params (Guid QuotationId, Guid ProjectId)[] projects) : IQuotationProjectLookup
{
    public Task<Guid?> FindProjectIdAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken) =>
        Task.FromResult(projects.Where(entry => entry.QuotationId == quotationId).Select(entry => (Guid?)entry.ProjectId).FirstOrDefault());
}

/// <summary>Los tipos de servicio de la configuración de Proyectos (spec 2026-12-15 de precio), archivados incluidos.</summary>
internal sealed class StubProjectServiceTypeDirectory(params ProjectServiceTypeFacts[] types) : IProjectServiceTypeDirectory
{
    public Task<IReadOnlyList<ProjectServiceTypeFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectServiceTypeFacts>>(types);
}

/// <summary>Los comentarios en memoria (spec 2026-12-15 §2): guarda lo que el caso de uso agrega, sin base. <see cref="FileIds"/> son
/// los archivos que algún comentario ya nombra.</summary>
internal sealed class InMemoryProjectQuotationCommentRepository : IProjectQuotationCommentRepository
{
    public List<ProjectQuotationComment> Added { get; } = [];

    public Task<IReadOnlyList<ProjectQuotationComment>> ListAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectQuotationComment>>(
            [.. Added.Where(comment => comment.TenantId == tenantId && comment.QuotationId == quotationId)
                .OrderByDescending(comment => comment.CreatedAt)]);

    public Task<bool> HasFileAsync(Guid tenantId, QuotationId quotationId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult(Added.Any(comment =>
            comment.TenantId == tenantId && comment.QuotationId == quotationId && comment.Files.Any(file => file.FileId == fileId)));

    public void Add(ProjectQuotationComment comment) => Added.Add(comment);
}

/// <summary>Storage visto desde los comentarios (spec 2026-12-15 §2): los archivos disponibles, cada uno de una cotización. Como el
/// adaptador real, un archivo de otra cotización responde igual que uno que no existe. Guarda con qué cotización se le preguntó.</summary>
internal sealed class StubProjectCommentAttachmentStorage : IProjectCommentAttachmentStorage
{
    private readonly Dictionary<Guid, (Guid QuotationId, ProjectCommentFileInfo Info)> _available = [];

    public List<Guid> OpenedFor { get; } = [];

    public ProjectCommentAttachmentCompletion Completion { get; set; } = ProjectCommentAttachmentCompletion.Available;

    /// <summary>Un archivo disponible de esa cotización.</summary>
    public Guid Seed(Guid quotationId, string name = "acta.pdf", string mimeType = "application/pdf", long sizeBytes = 2048)
    {
        var fileId = Guid.CreateVersion7();
        _available[fileId] = (quotationId, new ProjectCommentFileInfo(fileId, name, mimeType, sizeBytes));
        return fileId;
    }

    public Task<ProjectCommentUpload> OpenAsync(
        Guid tenantId, Guid quotationId, string name, string mimeType, long sizeBytes, CancellationToken cancellationToken)
    {
        OpenedFor.Add(quotationId);
        var fileId = Guid.CreateVersion7();
        return Task.FromResult(new ProjectCommentUpload(
            fileId,
            new Uri($"https://r2.test/{fileId}"),
            new Dictionary<string, string> { ["Content-Type"] = mimeType }));
    }

    public Task<ProjectCommentAttachmentCompletion> CompleteAsync(
        Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult(_available.TryGetValue(fileId, out var seeded) && seeded.QuotationId == quotationId
            ? Completion
            : ProjectCommentAttachmentCompletion.NotFound);

    public Task<ProjectCommentFileInfo?> FindAvailableAsync(
        Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult(_available.TryGetValue(fileId, out var seeded) && seeded.QuotationId == quotationId ? seeded.Info : null);

    public Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult(_available.TryGetValue(fileId, out var seeded) && seeded.QuotationId == quotationId
            ? new Uri($"https://r2.test/{fileId}")
            : null);
}

/// <summary>El puerto hacia las tareas de Soporte (spec 2026-12-15 §2) con los responsables que ofrece y la respuesta que se le pida.
/// Anota cada alta y cada vez que se le pregunta algo, para afirmar que el handler no lo consulta cuando <c>support</c> está apagado.</summary>
internal sealed class StubProjectQuotationTasks(params ProjectTaskAssignee[] assignees) : IProjectQuotationTasks
{
    public ProjectTaskCreationOutcome Outcome { get; set; } = ProjectTaskCreationOutcome.Created;

    /// <summary>El id con el que contesta el alta; fijo para poder compararlo con el de la tarea de estimación.</summary>
    public Guid TaskId { get; set; } = Guid.CreateVersion7();

    public List<ProjectTaskDraft> Created { get; } = [];

    public List<ProjectTaskView> Listed { get; } = [];

    /// <summary>El responsable real de la tarea que contesta el alta; <c>null</c>: el del borrador.</summary>
    public Guid? TaskAssignee { get; set; }

    /// <summary>El estado de la tarea que contesta el alta.</summary>
    public ProjectTaskState TaskState { get; set; } = ProjectTaskState.Pending;

    /// <summary>Si la tarea que contesta el alta se pidió de estimación; <c>null</c>: lo que dijo el borrador.</summary>
    public bool? RequestedAsEstimation { get; set; }

    /// <summary>La tarea que ya radicó la clave que se consulta con <see cref="FindByClientRequestAsync"/>; <c>null</c>: la clave es nueva.</summary>
    public ProjectTaskView? ByKey { get; set; }

    public int Calls { get; private set; }

    public Task<IReadOnlyList<ProjectTaskAssignee>> ListAssigneesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<IReadOnlyList<ProjectTaskAssignee>>(assignees);
    }

    public Task<ProjectTaskCreation> CreateAsync(ProjectTaskDraft draft, CancellationToken cancellationToken)
    {
        Calls++;
        Created.Add(draft);
        var view = new ProjectTaskView(
            TaskId, "TAR-0001", draft.Title, TaskAssignee ?? draft.AssigneeMemberId, "Tomás Rueda", draft.DueOn, TaskState,
            TaskState == ProjectTaskState.Done ? DateTimeOffset.UtcNow : null, RequestedAsEstimation ?? draft.IsEstimation);
        return Task.FromResult(
            new ProjectTaskCreation(Outcome, Outcome == ProjectTaskCreationOutcome.KeyTaken ? null : view));
    }

    public Task<IReadOnlyList<ProjectTaskView>> ListAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<IReadOnlyList<ProjectTaskView>>(Listed);
    }

    public Task<Guid?> FindAssigneeAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<Guid?>(null);
    }

    public Task<ProjectTaskView?> FindByClientRequestAsync(
        Guid tenantId, Guid quotationId, Guid clientRequestId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(ByKey);
    }

    public Task<bool> CanReadProjectsAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(assignees.Any(assignee => assignee.MemberId == memberId));
    }
}

/// <summary>Del repositorio de enlaces, sólo lo que lee el armado de la cotización de proyecto (spec 796): las aperturas que se le den,
/// anotando qué cotizaciones se pidieron en cada consulta.</summary>
internal sealed class StubProjectApprovalLinks(params (Guid QuotationId, ProjectQuotationViews Views)[] views)
    : IProjectApprovalLinkRepository
{
    public List<IReadOnlyCollection<Guid>> ViewQueries { get; } = [];

    public Task<IReadOnlyDictionary<Guid, ProjectQuotationViews>> ListViewsAsync(
        Guid tenantId, IReadOnlyCollection<QuotationId> quotationIds, CancellationToken cancellationToken)
    {
        ViewQueries.Add([.. quotationIds.Select(id => id.Value)]);
        IReadOnlyDictionary<Guid, ProjectQuotationViews> found = views
            .Where(view => quotationIds.Any(id => id.Value == view.QuotationId))
            .ToDictionary(view => view.QuotationId, view => view.Views);
        return Task.FromResult(found);
    }

    public Task<ProjectApprovalLink?> FindByTokenHashAsync(Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ProjectApprovalLink?> FindUntrackedByTokenHashAsync(
        Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<ProjectApprovalLink>> ListUnrevokedAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(ProjectApprovalLink link) => throw new NotSupportedException();

    public Task RevokeAsync(Guid tenantId, Guid linkId, DateTimeOffset now, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task RecordViewAsync(Guid tenantId, Guid linkId, DateTimeOffset viewedAt, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
