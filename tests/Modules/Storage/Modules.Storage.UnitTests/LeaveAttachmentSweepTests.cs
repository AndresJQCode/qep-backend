using Microsoft.Extensions.Logging.Abstractions;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.UnreferencedFiles;

namespace Modules.Storage.UnitTests;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias): el barrido diario purga el Soporte de la incapacidad que ninguna Solicitud nombra. Es el
/// mismo recorrido de <see cref="UnreferencedFileSweep"/>, pero no deja el archivo en <c>Deleted</c> con el objeto en R2: es dato de salud.
/// </summary>
public sealed class LeaveAttachmentSweepTests
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid TenantB = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeUnreferencedFiles _files = new();
    private readonly FakeFileReferences _references = new();
    private readonly FailingPublicObjectStorage _publicStorage = new();
    private readonly DeletingObjectStorage _objects = new();
    private readonly SweepAuditPublisher _audit = new();
    private readonly FakeDeletionState _deletions = new();

    [Fact]
    public async Task AnUnnamedLeaveAttachmentOlderThanADayIsPurgedWithItsObjects()
    {
        var file = Seed(TenantA, Now.AddDays(-2));
        var recent = Seed(TenantA, Now.AddHours(-23));
        var chatbot = _files.Seed(TenantA, FileOwnerType.ChatbotMedia, Now.AddDays(-2));

        var purged = await NewSweep().SweepAsync(Now, Ct);

        Assert.Equal(1, purged);
        Assert.Equal(FileResourceStatus.Purged, file.Status);
        Assert.Equal(Now, file.DeletedAt);
        Assert.Contains(file.StorageKey, _objects.DeletedKeys);
        Assert.Contains($"staging/tenants/{TenantA:N}/{file.Id.Value:N}", _objects.DeletedKeys);
        Assert.Equal(FileResourceStatus.Available, recent.Status);
        Assert.Equal(FileResourceStatus.Available, chatbot.Status);
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal(
            ((Guid?)TenantA, "storage.file.purged", "file", file.Id.ToString(), "leave_attachment_unreferenced", Now),
            (audit.TenantId, audit.Action, audit.ResourceType, audit.ResourceId, audit.Outcome, audit.OccurredAt));
        Assert.Equal([file.Id], _files.Committed);
        Assert.All(_references.Calls, call => Assert.DoesNotContain(recent.Id.Value, call.FileIds));
        Assert.All(_references.Calls, call => Assert.DoesNotContain(chatbot.Id.Value, call.FileIds));
    }

    // Es dato de salud: un huérfano se purga aunque nunca haya quedado disponible (sin subir, a medio revisar o en cuarentena).
    [Theory]
    [InlineData(FileResourceStatus.PendingUpload)]
    [InlineData(FileResourceStatus.PendingScan)]
    [InlineData(FileResourceStatus.Quarantined)]
    public async Task AnUnnamedLeaveAttachmentThatNeverBecameAvailableIsPurged(FileResourceStatus status)
    {
        var file = _files.Seed(TenantA, FileOwnerType.LeaveAttachment, Now.AddDays(-2), status);

        var purged = await NewSweep().SweepAsync(Now, Ct);

        Assert.Equal(1, purged);
        Assert.Equal(FileResourceStatus.Purged, file.Status);
        Assert.Contains(file.StorageKey, _objects.DeletedKeys);
        Assert.Contains($"staging/tenants/{TenantA:N}/{file.Id.Value:N}", _objects.DeletedKeys);
        Assert.Contains($"staging/tenants/{TenantA:N}/{file.Id.Value:N}.processed", _objects.DeletedKeys);
        Assert.Equal([file.Id], _files.Committed);
        Assert.Equal("storage.file.purged", Assert.Single(_audit.Entries).Action);
    }

    [Fact]
    public async Task ANamedOneIsKept()
    {
        var file = Seed(TenantA, Now.AddDays(-30));
        _references.Reference(TenantA, file.Id.Value);

        var purged = await NewSweep().SweepAsync(Now, Ct);

        Assert.Equal(0, purged);
        Assert.Equal(FileResourceStatus.Available, file.Status);
        Assert.Empty(_files.Claimed);
        Assert.Empty(_objects.DeletedKeys);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task ItIsKeptWhenTheSecondQuestionFindsItNamed()
    {
        var file = Seed(TenantA, Now.AddDays(-2));
        _references.ReferenceAfterFirstAsk(TenantA, file.Id.Value);

        var purged = await NewSweep().SweepAsync(Now, Ct);

        Assert.Equal(0, purged);
        Assert.Equal(FileResourceStatus.Available, file.Status);
        Assert.Equal([file.Id], _files.Abandoned);
        Assert.Empty(_objects.DeletedKeys);
        Assert.Empty(_audit.Entries);
    }

    // Falla cerrado: sin saber qué nombra Nómina no se borra nada de ese tenant; los demás siguen.
    [Fact]
    public async Task AFailingReferenceQuestionKeepsEveryFileOfThatTenant()
    {
        var first = Seed(TenantA, Now.AddDays(-2));
        var second = Seed(TenantA, Now.AddDays(-3));
        var other = Seed(TenantB, Now.AddDays(-2));
        _references.FailingTenant = TenantA;

        var purged = await NewSweep().SweepAsync(Now, Ct);

        Assert.Equal(1, purged);
        Assert.Equal(FileResourceStatus.Available, first.Status);
        Assert.Equal(FileResourceStatus.Available, second.Status);
        Assert.Equal(FileResourceStatus.Purged, other.Status);
        Assert.DoesNotContain(_objects.DeletedKeys, key => key.Contains($"{TenantA:N}", StringComparison.Ordinal));
    }

    // Tarjeta 623: el camino que purga también salta la empresa en eliminación.
    [Fact]
    public async Task AnAttachmentOfATenantBeingDeletedIsNotPurged()
    {
        var deleted = Seed(TenantA, Now.AddDays(-2));
        var other = Seed(TenantB, Now.AddDays(-2));
        _deletions.Requested.Add(TenantA);

        var purged = await NewSweep().SweepAsync(Now, Ct);

        Assert.Equal(1, purged);
        Assert.Equal(FileResourceStatus.Available, deleted.Status);
        Assert.Equal(FileResourceStatus.Purged, other.Status);
        Assert.DoesNotContain(_objects.DeletedKeys, key => key.Contains($"{TenantA:N}", StringComparison.Ordinal));
    }

    private FileResource Seed(Guid tenantId, DateTimeOffset createdAt) =>
        _files.Seed(tenantId, FileOwnerType.LeaveAttachment, createdAt);

    private LeaveAttachmentSweep NewSweep()
    {
        var publication = new FilePublication(_publicStorage, new FixedClock(Now));
        return new LeaveAttachmentSweep(
            _files,
            _references,
            new UnreferencedFileReleaser(
                _files,
                publication,
                new FileObjectPurge(_objects, publication),
                _audit,
                NullLogger<UnreferencedFileReleaser>.Instance),
            _deletions,
            NullLogger<LeaveAttachmentSweep>.Instance);
    }

    /// <summary>El bucket privado de la purga: sólo anota las claves borradas.</summary>
    private sealed class DeletingObjectStorage : IObjectStorage
    {
        public List<string> DeletedKeys { get; } = [];

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            DeletedKeys.Add(key);
            return Task.CompletedTask;
        }

        public Task<Uri> CreatePresignedUploadUrlAsync(string key, string contentType, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Uri> CreatePresignedDownloadUrlAsync(string key, string? downloadFileName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Uri> CreatePresignedDownloadUrlAsync(
            string key, TimeSpan expiry, string? downloadFileName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public string ChecksumOf(byte[] content) => throw new NotSupportedException();

        public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PromoteAsync(string sourceKey, string destinationKey, string expectedChecksum, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<byte[]> DownloadAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UploadAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task UploadAsync(string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<StoredObjectStream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
