using FluentValidation;
using Modules.Quotations.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2 (D-14): los adjuntos de los comentarios de una cotización de proyecto sobre Storage. Son de dueño de sistema
/// <see cref="FileOwnerType.ProjectQuotation"/> con la cotización como dueño: el par <c>(ProjectQuotation, quotationId)</c> impide
/// completar, encontrar o descargar un archivo de otra cotización (CA-5).
/// </summary>
public sealed class ProjectCommentAttachmentStorageTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid QuotationId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeStorageSystemUploads _uploads = new();

    private ProjectCommentAttachmentStorage NewStorage() => new(_uploads);

    [Fact]
    public async Task OpenCreatesAFileOwnedByTheQuotationWithTheTenMegabyteCap()
    {
        var upload = await NewStorage().OpenAsync(TenantId, QuotationId, "acta.pdf", "application/pdf", 182_044, Ct);

        var opened = Assert.Single(_uploads.Opens);
        Assert.Equal((TenantId, FileOwnerType.ProjectQuotation, QuotationId), (opened.TenantId, opened.OwnerType, opened.OwnerId));
        Assert.Equal(("acta.pdf", "application/pdf", 182_044L, 10_485_760L), (opened.Name, opened.MimeType, opened.SizeBytes, opened.MaxSizeBytes));
        Assert.Equal(_uploads.Session.FileId, upload.FileId);
        Assert.Equal(_uploads.Session.UploadUrl, upload.UploadUrl);
        Assert.Equal(_uploads.Session.Headers, upload.Headers);
    }

    [Theory]
    [InlineData("storage.file.name_invalid", "Name")]
    [InlineData("storage.file.type_not_allowed", "Name")]
    [InlineData("storage.file.mime_mismatch", "MimeType")]
    [InlineData("storage.file.size_invalid", "SizeBytes")]
    public async Task WhenStorageSeesTheDeclarationDifferentlyItIs422OnItsField(string code, string field)
    {
        var storage = new ProjectCommentAttachmentStorage(new RejectingUploads(code));

        var error = await Assert.ThrowsAsync<ValidationException>(
            () => storage.OpenAsync(TenantId, QuotationId, "acta.pdf", "application/pdf", 182_044, Ct));

        Assert.Equal(field, Assert.Single(error.Errors).PropertyName);
    }

    [Theory]
    [InlineData(SystemUploadOutcome.Available, ProjectCommentAttachmentCompletion.Available)]
    [InlineData(SystemUploadOutcome.Rejected, ProjectCommentAttachmentCompletion.Rejected)]
    [InlineData(SystemUploadOutcome.ObjectMissing, ProjectCommentAttachmentCompletion.NotUploaded)]
    [InlineData(SystemUploadOutcome.NotFound, ProjectCommentAttachmentCompletion.NotFound)]
    public async Task CompleteMapsTheOutcome(SystemUploadOutcome outcome, ProjectCommentAttachmentCompletion expected)
    {
        var fileId = _uploads.Seed(TenantId, FileOwnerType.ProjectQuotation, QuotationId, outcome, "application/pdf");

        Assert.Equal(expected, await NewStorage().CompleteAsync(TenantId, QuotationId, fileId, Ct));
    }

    [Fact]
    public async Task AFileOfAnotherQuotationIsNotCompletedFoundNorDownloaded()
    {
        var foreign = _uploads.Seed(
            TenantId, FileOwnerType.ProjectQuotation, Guid.CreateVersion7(), SystemUploadOutcome.Available, "application/pdf");

        Assert.Equal(ProjectCommentAttachmentCompletion.NotFound, await NewStorage().CompleteAsync(TenantId, QuotationId, foreign, Ct));
        Assert.Null(await NewStorage().FindAvailableAsync(TenantId, QuotationId, foreign, Ct));
        Assert.Null(await NewStorage().CreateDownloadUrlAsync(TenantId, QuotationId, foreign, Ct));
        Assert.Empty(_uploads.Downloads);
    }

    [Fact]
    public async Task AnAvailableFileOfThisQuotationIsFoundWithWhatStorageVerifiedAndDownloaded()
    {
        var own = _uploads.Seed(
            TenantId, FileOwnerType.ProjectQuotation, QuotationId, SystemUploadOutcome.Available, "application/pdf", 4096,
            name: "acta-verificada.pdf");
        var rejected = _uploads.Seed(TenantId, FileOwnerType.ProjectQuotation, QuotationId, SystemUploadOutcome.Rejected, "application/pdf");

        var info = await NewStorage().FindAvailableAsync(TenantId, QuotationId, own, Ct);

        Assert.Equal(new ProjectCommentFileInfo(own, "acta-verificada.pdf", "application/pdf", 4096), info);
        Assert.Null(await NewStorage().FindAvailableAsync(TenantId, QuotationId, rejected, Ct));
        Assert.Null(await NewStorage().CreateDownloadUrlAsync(TenantId, QuotationId, rejected, Ct));
        Assert.NotNull(await NewStorage().CreateDownloadUrlAsync(TenantId, QuotationId, own, Ct));
        Assert.Equal([own], _uploads.Downloads);
    }

    /// <summary>Un Storage que rechaza la declaración al abrir: el validador de Quotations es un subconjunto de su política, así que
    /// por declaración no se llega ahí.</summary>
    private sealed class RejectingUploads(string code) : IStorageSystemUploads
    {
        public Task<SystemUploadSession> OpenAsync(
            Guid tenantId, FileOwnerType ownerType, Guid ownerId, string name, string mimeType, long sizeBytes, long maxSizeBytes,
            CancellationToken cancellationToken) =>
            throw new StorageDomainException(code, "Rejected.");

        public Task<SystemUploadResult> CompleteAsync(
            Guid tenantId, Guid fileId, FileOwnerType ownerType, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SystemFileInfo?> FindAvailableAsync(
            Guid tenantId, Guid fileId, FileOwnerType ownerType, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Uri> CreateDownloadUrlAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SystemStoredFile> StoreAsync(
            Guid tenantId, FileOwnerType ownerType, Guid ownerId, string name, string mimeType, byte[] content, long maxSizeBytes,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
