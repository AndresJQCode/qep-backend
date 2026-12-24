using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>Completar una subida de sistema y traducir su resultado (tarjeta 731): un solo sitio para los adaptadores.</summary>
public sealed class SystemUploadCompletionTests
{
    private const FileOwnerType OwnerType = FileOwnerType.SupportTicket;
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OwnerId = Guid.CreateVersion7();
    private static readonly SystemUploadAnswers<string> Answers = new("available", "notUploaded", "rejected", "notFound");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(SystemUploadOutcome.Available, "available")]
    [InlineData(SystemUploadOutcome.ObjectMissing, "notUploaded")]
    [InlineData(SystemUploadOutcome.Rejected, "rejected")]
    [InlineData(SystemUploadOutcome.NotFound, "notFound")]
    public async Task EveryOutcomeHasItsAnswer(SystemUploadOutcome outcome, string expected) =>
        Assert.Equal(expected, await new OutcomeUploads(outcome).CompleteAsync(TenantId, Guid.CreateVersion7(), OwnerType, OwnerId, Answers, Ct));

    [Fact]
    public async Task AnUnknownOutcomeIsNotFound() =>
        Assert.Equal(
            "notFound",
            await new OutcomeUploads((SystemUploadOutcome)99)
                .CompleteAsync(TenantId, Guid.CreateVersion7(), OwnerType, OwnerId, Answers, Ct));

    [Fact]
    public async Task AFileThatVanishedIsNotFound()
    {
        var uploads = new OutcomeUploads(SystemUploadOutcome.Available);

        var answer = await uploads.CompleteWithFileAsync(
            TenantId, Guid.CreateVersion7(), OwnerType, OwnerId, file => file.Name, "notUploaded", "rejected", "notFound", Ct);

        Assert.Equal("notFound", answer);
        Assert.Equal(1, uploads.Reads);
    }

    [Fact]
    public async Task WithoutAskingForTheFileItIsNotRead()
    {
        var uploads = new OutcomeUploads(SystemUploadOutcome.Available);

        await uploads.CompleteAsync(TenantId, Guid.CreateVersion7(), OwnerType, OwnerId, Answers, Ct);

        Assert.Equal(0, uploads.Reads);
    }

    /// <summary>Un Storage que termina en un resultado fijo y ya no tiene el archivo.</summary>
    private sealed class OutcomeUploads(SystemUploadOutcome outcome) : IStorageSystemUploads
    {
        public int Reads { get; private set; }

        public Task<SystemUploadResult> CompleteAsync(
            Guid tenantId, Guid fileId, FileOwnerType ownerType, Guid ownerId, CancellationToken cancellationToken) =>
            Task.FromResult(new SystemUploadResult(outcome));

        public Task<SystemFileInfo?> FindAvailableAsync(
            Guid tenantId, Guid fileId, FileOwnerType ownerType, Guid ownerId, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<SystemFileInfo?>(null);
        }

        public Task<SystemUploadSession> OpenAsync(
            Guid tenantId, FileOwnerType ownerType, Guid ownerId, string name, string mimeType, long sizeBytes, long maxSizeBytes,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Uri> CreateDownloadUrlAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SystemStoredFile> StoreAsync(
            Guid tenantId, FileOwnerType ownerType, Guid ownerId, string name, string mimeType, byte[] content, long maxSizeBytes,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
