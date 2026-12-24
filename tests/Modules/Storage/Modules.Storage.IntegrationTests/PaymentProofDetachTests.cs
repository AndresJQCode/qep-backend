using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Infrastructure.PaymentProofs;
using Qep.Testing;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// El retiro de un comprobante que su pedido soltó (spec 2026-09-16, D19): uno movido pierde su copia
/// pública y uno en staging/ su temporal y la copia que alcanzó a hacer el adjunto; los dos quedan
/// Purged y auditados. Se respeta el que otro pedido todavía usa, cada mensaje se aplica una vez, un
/// borrado fallido no guarda nada, un archivo User conserva su original y el movimiento salta lo que ya
/// se purgó.
/// </summary>
public sealed class PaymentProofDetachTests
{
    [Fact]
    public async Task AMovedProofIsPurgedAndItsPublicObjectDeleted()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, publicKey) = await MovedProofAsync(client, factory);
        var messageId = await AddDetachedEventAsync(factory, (fileId, publicKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        var row = await ReadFileAsync(database.GetConnectionString(), fileId);
        Assert.Equal("Purged", row.Status);
        Assert.False(factory.PublicObjectStorage.Exists(publicKey));
        Assert.Equal([publicKey], factory.PublicObjectStorage.DeletedKeys);
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
        var audit = Assert.Single(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
        Assert.Equal(fileId.ToString(), audit.ResourceId);
        Assert.Equal("file", audit.ResourceType);
        Assert.Equal("payment_proof_detached", audit.Outcome);
        Assert.Equal("System", audit.ActorType);
        Assert.Equal(TenantId, audit.TenantId);
    }

    // Tarjeta 623, exención: el retiro ejecuta algo que Quotations ya pidió. Saltarlo dejaría pública una copia que Storage puede
    // no tener registrada y que ningún purgador conoce.
    [Fact]
    public async Task ADetachedCopyOfATenantBeingDeletedIsStillDeleted()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, _) = await MovedProofAsync(client, factory);
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        await AddDetachedEventAsync(factory, (fileId, detachedKey));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, TenantId, completed: true);

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.False(factory.PublicObjectStorage.Exists(detachedKey));
    }

    // D19 con Quotations:PaymentProofs:PublicLinks apagada: sin copia, sólo el temporal.
    [Fact]
    public async Task AStagedProofWithoutACopyIsPurgedWithItsStagingObject()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var messageId = await AddDetachedEventAsync(factory, (proof.FileId, null));

        Assert.Equal(1, await RunDetachAsync(factory));

        var row = await ReadFileAsync(database.GetConnectionString(), proof.FileId);
        Assert.Equal("Purged", row.Status);
        Assert.False(factory.ObjectStorage.Exists(proof.StagingKey));
        Assert.Empty(factory.PublicObjectStorage.DeletedKeys);
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
    }

    // La carrera de D19: el comprobante se suelta antes de que se procese su adjunto. Se borran el
    // temporal y la copia que el adjunto alcanzó a hacer, y el movimiento, que llega después, lo salta
    // sin fallar y marca su mensaje.
    [Fact]
    public async Task AProofDetachedBeforeItsMoveLosesItsCopyAndTheMoveSkipsIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var publicKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(publicKey, DateTimeOffset.UtcNow);
        var attachedId = await AddAttachedEventAsync(factory, (proof.FileId, publicKey));
        await AddDetachedEventAsync(factory, (proof.FileId, publicKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        var row = await ReadFileAsync(database.GetConnectionString(), proof.FileId);
        Assert.Equal("Purged", row.Status);
        Assert.Null(row.PublicStorageKey);
        Assert.False(factory.ObjectStorage.Exists(proof.StagingKey));
        Assert.False(factory.PublicObjectStorage.Exists(publicKey));

        Assert.Equal(1, await RunMoveAsync(factory));

        row = await ReadFileAsync(database.GetConnectionString(), proof.FileId);
        Assert.Equal("Purged", row.Status);
        Assert.Null(row.PublicStorageKey);
        Assert.True(await IsProcessedByMoveAsync(factory, attachedId));
    }

    // Otro pedido todavía lo usa: no se borra nada y el mensaje se marca igual.
    [Fact]
    public async Task AProofStillReferencedIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, publicKey) = await MovedProofAsync(client, factory);
        factory.FileReferences.Reference(fileId);
        var messageId = await AddDetachedEventAsync(factory, (fileId, publicKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        var row = await ReadFileAsync(database.GetConnectionString(), fileId);
        Assert.Equal("Available", row.Status);
        Assert.Equal(publicKey, row.PublicStorageKey);
        Assert.True(factory.PublicObjectStorage.Exists(publicKey));
        Assert.Empty(factory.PublicObjectStorage.DeletedKeys);
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
        Assert.DoesNotContain(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
    }

    // El inbox no repite un mensaje, y un segundo mensaje por un archivo ya purgado no borra ni audita
    // de nuevo.
    [Fact]
    public async Task ADetachIsAppliedOnlyOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, publicKey) = await MovedProofAsync(client, factory);
        await AddDetachedEventAsync(factory, (fileId, publicKey));
        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal(0, await RunDetachAsync(factory));
        await AddDetachedEventAsync(factory, (fileId, publicKey));
        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), fileId)).Status);
        Assert.Equal([publicKey], factory.PublicObjectStorage.DeletedKeys);
        Assert.Single(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
    }

    // Mismo orden que D9: si un borrado falla no se guarda nada y el mensaje vuelve en el tick siguiente.
    [Fact]
    public async Task WhenADeleteFailsNothingIsSavedAndTheMessageComesBack()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var messageId = await AddDetachedEventAsync(factory, (proof.FileId, null));
        factory.ObjectStorage.FailingDeleteKey = proof.StagingKey;

        Assert.Equal(0, await RunDetachAsync(factory));

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(proof.StagingKey));
        Assert.False(await IsProcessedByDetachAsync(factory, messageId));
        Assert.DoesNotContain(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");

        factory.ObjectStorage.FailingDeleteKey = null;
        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.False(factory.ObjectStorage.Exists(proof.StagingKey));
    }

    // D13 y D19: un comprobante User conserva su original privado; sólo se borra la copia de ese
    // adjunto, que era única.
    [Fact]
    public async Task AUserFileKeepsItsOriginalAndLosesOnlyTheCopyOfThatAttachment()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var file = await CreateAvailableAsync(client, factory, "User", "comprobante.pdf", "application/pdf", Pdf());
        var privateKey = (await ReadFileAsync(database.GetConnectionString(), file.FileId)).StorageKey;
        var copyKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(copyKey, DateTimeOffset.UtcNow);
        await AddDetachedEventAsync(factory, (file.FileId, copyKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), file.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(privateKey));
        Assert.False(factory.PublicObjectStorage.Exists(copyKey));
        var audit = Assert.Single(
            await AuditEventsAsync(factory), entry => entry.Action == "storage.public_object.purged");
        Assert.Equal(copyKey, audit.ResourceId);
        Assert.Equal("public_object", audit.ResourceType);
        Assert.Equal("payment_proof_detached", audit.Outcome);
        Assert.Equal(TenantId, audit.TenantId);
    }

    // Revisión de Task 7 (I1), aplicada al retiro: un mensaje mal formado nunca se va a poder aplicar.
    // Se marca en vez de reintentarse cada 3 s, y un lote entero de ellos no tapa al válido que llega
    // después.
    [Fact]
    public async Task MalformedMessagesAreMarkedAndDoNotBlockALaterValidMessage()
    {
        const int batchSize = 20;
        string[] malformedPayloads =
        [
            """{"orderId":"01900000-0000-7000-8000-0000000000aa","proofs":[]}""",
            """{"tenantId":"not-a-guid","proofs":[]}""",
            """[]""",
            """{"tenantId":"01900000-0000-7000-8000-000000000001","proofs":[{"publicStorageKey":null}]}""",
        ];
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var malformedIds = new List<Guid>();
        for (var index = 0; index < batchSize; index++)
        {
            malformedIds.Add(await AddDetachedEventPayloadAsync(
                factory, malformedPayloads[index % malformedPayloads.Length]));
        }

        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var validId = await AddDetachedEventAsync(factory, (proof.FileId, null));

        await RunDetachAsync(factory);
        await RunDetachAsync(factory);

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.True(await IsProcessedByDetachAsync(factory, validId));
        foreach (var malformedId in malformedIds)
        {
            Assert.True(await IsProcessedByDetachAsync(factory, malformedId));
        }
    }

    // Un mensaje con varios archivos cuyo segundo borrado falla: el primero queda purgado y guardado
    // —no Available sin objeto—, el mensaje vuelve, y el reintento salta el ya purgado y termina el
    // resto sin auditarlo dos veces.
    [Fact]
    public async Task AFailureMidMessageKeepsWhatWasPurgedAndTheRetryFinishesTheRest()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var first = await CreateAvailableAsync(client, factory, "PaymentProof", "primero.pdf", "application/pdf", Pdf());
        var second = await CreateAvailableAsync(client, factory, "PaymentProof", "segundo.pdf", "application/pdf", Pdf());
        var messageId = await AddDetachedEventAsync(factory, (first.FileId, null), (second.FileId, null));
        factory.ObjectStorage.FailingDeleteKey = second.StagingKey;

        Assert.Equal(0, await RunDetachAsync(factory));

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), first.FileId)).Status);
        Assert.False(factory.ObjectStorage.Exists(first.StagingKey));
        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), second.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(second.StagingKey));
        Assert.False(await IsProcessedByDetachAsync(factory, messageId));

        factory.ObjectStorage.FailingDeleteKey = null;
        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), second.FileId)).Status);
        Assert.False(factory.ObjectStorage.Exists(second.StagingKey));
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
        var purged = (await AuditEventsAsync(factory))
            .Where(entry => entry.Action == "storage.file.purged")
            .Select(entry => entry.ResourceId)
            .Order()
            .ToArray();
        Assert.Equal(new[] { first.FileId.ToString(), second.FileId.ToString() }.Order().ToArray(), purged);
    }

    // Sin ninguna sonda registrada no se puede saber si otro pedido usa el archivo: no se purga nada y
    // el mensaje queda pendiente, así se aplica cuando haya sondas.
    [Fact]
    public async Task WithoutProbesNothingIsPurgedAndTheMessageWaits()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var messageId = await AddDetachedEventAsync(factory, (proof.FileId, null));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = ActivatorUtilities.CreateInstance<PaymentProofDetachProcessor>(
                scope.ServiceProvider, new List<IFileReferenceProbe>());
            Assert.Equal(0, await processor.ProcessPendingAsync(TestContext.Current.CancellationToken));
        }

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(proof.StagingKey));
        Assert.False(await IsProcessedByDetachAsync(factory, messageId));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
    }

    // Revisión de Task 7 (I2), aplicada al retiro: un timeout de R2 llega como TaskCanceledException sin
    // que nadie haya pedido apagar el host. Es transitorio: el mensaje no se marca y vuelve.
    [Fact]
    public async Task ACancellationThatIsNotAShutdownIsRetriedOnTheNextTick()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var messageId = await AddDetachedEventAsync(factory, (proof.FileId, null));
        factory.ObjectStorage.FailingDeleteKey = proof.StagingKey;
        factory.ObjectStorage.DeleteFailure = new TaskCanceledException("Simulated R2 timeout.");

        Assert.Equal(0, await RunDetachAsync(factory));

        Assert.False(await IsProcessedByDetachAsync(factory, messageId));
        Assert.True(factory.ObjectStorage.Exists(proof.StagingKey));

        factory.ObjectStorage.FailingDeleteKey = null;
        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
    }

    // Revisión de Task 7 (M2), aplicada al retiro: un archivo de otro tenant no se toca, y el mensaje
    // se marca igual.
    [Fact]
    public async Task AnEntryWhoseFileBelongsToAnotherTenantIsSkipped()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, publicKey) = await MovedProofAsync(client, factory);
        var messageId = await AddDetachedEventForTenantAsync(factory, Guid.CreateVersion7(), (fileId, publicKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), fileId)).Status);
        Assert.True(factory.PublicObjectStorage.Exists(publicKey));
        Assert.Empty(factory.PublicObjectStorage.DeletedKeys);
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
    }

    // Revisión final (I2): Quotations sólo emite la clave de un adjunto que ningún comprobante conserva.
    // Si el archivo sigue retenido por otro adjunto, esa copia igual se borra cuando es distinta de la
    // clave del archivo y nadie la referencia; el archivo y su propia copia se quedan.
    [Fact]
    public async Task TheDetachedCopyOfARetainedProofIsDeletedWhenNothingReferencesIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, movedKey) = await MovedProofAsync(client, factory);
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        factory.FileReferences.Reference(fileId);
        var messageId = await AddDetachedEventAsync(factory, (fileId, detachedKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        var row = await ReadFileAsync(database.GetConnectionString(), fileId);
        Assert.Equal("Available", row.Status);
        Assert.Equal(movedKey, row.PublicStorageKey);
        Assert.True(factory.PublicObjectStorage.Exists(movedKey));
        Assert.Equal([detachedKey], factory.PublicObjectStorage.DeletedKeys);
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
        var audit = Assert.Single(
            await AuditEventsAsync(factory), entry => entry.Action == "storage.public_object.purged");
        Assert.Equal(detachedKey, audit.ResourceId);
        Assert.Equal("payment_proof_detached", audit.Outcome);
        Assert.DoesNotContain(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
    }

    // Revisión final (I2): lo mismo con un comprobante que todavía está en staging/ —reemplazado por su
    // propio archivo antes de moverse—: la copia vieja se borra y el temporal se queda.
    [Fact]
    public async Task TheDetachedCopyOfARetainedStagedProofIsDeletedAndItsStagingObjectKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        factory.FileReferences.Reference(proof.FileId);
        await AddDetachedEventAsync(factory, (proof.FileId, detachedKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(proof.StagingKey));
        Assert.False(factory.PublicObjectStorage.Exists(detachedKey));
    }

    // Revisión final (I2): purgar un archivo movido borra su clave y también la copia del adjunto, si es
    // otra.
    [Fact]
    public async Task PurgingAMovedProofAlsoDeletesTheDetachedCopyWithAnotherKey()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, movedKey) = await MovedProofAsync(client, factory);
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        await AddDetachedEventAsync(factory, (fileId, detachedKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), fileId)).Status);
        Assert.False(factory.PublicObjectStorage.Exists(movedKey));
        Assert.False(factory.PublicObjectStorage.Exists(detachedKey));
    }

    // Revisión final (I2): un archivo ya purgado (por el barrido, o por otro retiro) no deja viva la copia
    // que trae el evento.
    [Fact]
    public async Task TheDetachedCopyOfAnAlreadyPurgedProofIsDeleted()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        await AddDetachedEventAsync(factory, (proof.FileId, null));
        Assert.Equal(1, await RunDetachAsync(factory));
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        await AddDetachedEventAsync(factory, (proof.FileId, detachedKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.False(factory.PublicObjectStorage.Exists(detachedKey));
    }

    // Revisión final (I2): una copia que algo todavía referencia (otro pedido, otro archivo) no se borra.
    [Fact]
    public async Task ADetachedCopyStillReferencedIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (fileId, _) = await MovedProofAsync(client, factory);
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        factory.FileReferences.Reference(fileId);
        factory.PublicReferences.Reference(detachedKey);
        var messageId = await AddDetachedEventAsync(factory, (fileId, detachedKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.True(factory.PublicObjectStorage.Exists(detachedKey));
        Assert.Empty(factory.PublicObjectStorage.DeletedKeys);
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
    }

    // Tarjeta 716: el comprobante se suelta y se pide la eliminación antes de que el movimiento lo registre. La purga de Storage borra la
    // fila sin conocer la copia pública, así que sólo el retiro, que llega después, sabe su clave.
    [Fact]
    public async Task TheCopyOfADetachedProofWhoseRowWasPurgedWithItsTenantIsDeleted()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var publicKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(publicKey, DateTimeOffset.UtcNow);
        await AddAttachedEventAsync(factory, (proof.FileId, publicKey));
        var messageId = await AddDetachedEventAsync(factory, (proof.FileId, publicKey));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, TenantId, completed: true);
        Assert.Equal(1, await RunMoveAsync(factory));
        Assert.Equal(1, await PurgeTenantFilesAsync(factory, TenantId));
        Assert.True(factory.PublicObjectStorage.Exists(publicKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.False(factory.PublicObjectStorage.Exists(publicKey));
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
        var audit = Assert.Single(
            await AuditEventsAsync(factory), entry => entry.Action == "storage.public_object.purged");
        Assert.Equal(publicKey, audit.ResourceId);
        Assert.Equal("payment_proof_detached", audit.Outcome);
    }

    // Tarjeta 716: sin fila también puede ser "el archivo es de otra empresa", así que lo que alguien referencia se queda.
    [Fact]
    public async Task ADetachedCopyWithoutARowThatIsStillReferencedIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        factory.PublicReferences.Reference(detachedKey);
        var messageId = await AddDetachedEventAsync(factory, (Guid.CreateVersion7(), detachedKey));

        Assert.Equal(1, await RunDetachAsync(factory));

        Assert.True(factory.PublicObjectStorage.Exists(detachedKey));
        Assert.Empty(factory.PublicObjectStorage.DeletedKeys);
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
    }

    // Tarjeta 716: sin sondas de claves públicas no se sabe si otra cosa la usa, así que la copia se queda.
    [Fact]
    public async Task WithoutPublicProbesTheCopyWithoutARowIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var detachedKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(detachedKey, DateTimeOffset.UtcNow);
        var messageId = await AddDetachedEventAsync(factory, (Guid.CreateVersion7(), detachedKey));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = ActivatorUtilities.CreateInstance<PaymentProofDetachProcessor>(
                scope.ServiceProvider, new List<IPublicObjectReferenceProbe>());
            Assert.Equal(1, await processor.ProcessPendingAsync(TestContext.Current.CancellationToken));
        }

        Assert.True(factory.PublicObjectStorage.Exists(detachedKey));
        Assert.True(await IsProcessedByDetachAsync(factory, messageId));
    }

    // Un comprobante v2 ya movido, con su copia en el bucket público en memoria.
    private static async Task<(Guid FileId, string PublicKey)> MovedProofAsync(
        HttpClient client, StorageApiFactory factory)
    {
        var proof = await CreateAvailableAsync(
            client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var publicKey = NewPublicKey(".pdf");
        factory.PublicObjectStorage.Put(publicKey, DateTimeOffset.UtcNow);
        await AddAttachedEventAsync(factory, (proof.FileId, publicKey));
        Assert.Equal(1, await RunMoveAsync(factory));
        return (proof.FileId, publicKey);
    }
}
