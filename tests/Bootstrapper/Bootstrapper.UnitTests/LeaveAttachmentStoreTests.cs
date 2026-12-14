using FluentValidation;
using Modules.Payroll.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias): el Soporte de la incapacidad sobre Storage. Es de dueño de sistema
/// <see cref="FileOwnerType.LeaveAttachment"/> con el empleado como dueño: el par <c>(LeaveAttachment, employeeId)</c> impide que un
/// empleado nombre o descargue un archivo que subió otro.
/// </summary>
public sealed class LeaveAttachmentStoreTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid EmployeeId = Guid.CreateVersion7();
    private static readonly DateTimeOffset UploadedAt = new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeStorageSystemUploads _uploads = new();

    private LeaveAttachmentStore NewStore() => new(_uploads);

    [Fact]
    public async Task OpenCreatesALeaveAttachmentOwnedByTheEmployeeWithTheTenMegabyteCap()
    {
        var session = await NewStore().OpenUploadAsync(TenantId, EmployeeId, "incapacidad-eps.pdf", "application/pdf", 182_044, Ct);

        var opened = Assert.Single(_uploads.Opens);
        Assert.Equal((TenantId, FileOwnerType.LeaveAttachment, EmployeeId), (opened.TenantId, opened.OwnerType, opened.OwnerId));
        Assert.Equal(
            ("incapacidad-eps.pdf", "application/pdf", 182_044L, 10_485_760L),
            (opened.Name, opened.MimeType, opened.SizeBytes, opened.MaxSizeBytes));
        Assert.Equal(_uploads.Session.FileId, session.FileId);
        Assert.Equal(_uploads.Session.UploadUrl, session.UploadUrl);
        Assert.Equal(_uploads.Session.Headers, session.Headers);
    }

    [Theory]
    [InlineData("storage.file.type_not_allowed")]
    [InlineData("storage.file.mime_mismatch")]
    [InlineData("storage.file.size_invalid")]
    public async Task WhenStorageRejectsTheDeclarationItIs422OnFileName(string code)
    {
        var store = new LeaveAttachmentStore(new RejectingUploads(code));

        var error = await Assert.ThrowsAsync<ValidationException>(
            () => store.OpenUploadAsync(TenantId, EmployeeId, "incapacidad-eps.pdf", "application/pdf", 182_044, Ct));

        var failure = Assert.Single(error.Errors);
        Assert.Equal("fileName", failure.PropertyName);
        Assert.Equal("Sube un PDF o una imagen (JPG, PNG o WEBP).", failure.ErrorMessage);
    }

    [Fact]
    public async Task CompleteGivesTheStoredNameAndWhenItWasUploaded()
    {
        var fileId = _uploads.Seed(
            TenantId, FileOwnerType.LeaveAttachment, EmployeeId, SystemUploadOutcome.Available, "application/pdf",
            createdAt: UploadedAt, name: "incapacidad-verificada.pdf");

        var file = await NewStore().CompleteAsync(TenantId, EmployeeId, fileId, Ct);

        Assert.Equal(new LeaveAttachmentFile(LeaveAttachmentState.Available, "incapacidad-verificada.pdf", UploadedAt), file);
    }

    [Theory]
    [InlineData(SystemUploadOutcome.ObjectMissing, LeaveAttachmentState.NotUploaded)]
    [InlineData(SystemUploadOutcome.Rejected, LeaveAttachmentState.Rejected)]
    [InlineData(SystemUploadOutcome.NotFound, LeaveAttachmentState.NotFound)]
    public async Task CompleteMapsTheOutcome(SystemUploadOutcome outcome, LeaveAttachmentState expected)
    {
        var fileId = _uploads.Seed(TenantId, FileOwnerType.LeaveAttachment, EmployeeId, outcome, "application/pdf");

        var file = await NewStore().CompleteAsync(TenantId, EmployeeId, fileId, Ct);

        Assert.Equal(new LeaveAttachmentFile(expected, null, null), file);
    }

    [Fact]
    public async Task CompleteOfAnotherEmployeesFileIsNotFound()
    {
        var fileId = _uploads.Seed(
            TenantId, FileOwnerType.LeaveAttachment, Guid.CreateVersion7(), SystemUploadOutcome.Available, "application/pdf");

        var file = await NewStore().CompleteAsync(TenantId, EmployeeId, fileId, Ct);

        Assert.Equal(new LeaveAttachmentFile(LeaveAttachmentState.NotFound, null, null), file);
    }

    [Fact]
    public async Task TheDownloadUrlIsOnlyForAnAvailableFileOfThatEmployee()
    {
        var own = _uploads.Seed(TenantId, FileOwnerType.LeaveAttachment, EmployeeId, SystemUploadOutcome.Available, "application/pdf");
        var foreign = _uploads.Seed(
            TenantId, FileOwnerType.LeaveAttachment, Guid.CreateVersion7(), SystemUploadOutcome.Available, "application/pdf");
        var rejected = _uploads.Seed(TenantId, FileOwnerType.LeaveAttachment, EmployeeId, SystemUploadOutcome.Rejected, "application/pdf");

        Assert.Null(await NewStore().CreateDownloadUrlAsync(TenantId, EmployeeId, foreign, Ct));
        Assert.Null(await NewStore().CreateDownloadUrlAsync(TenantId, EmployeeId, rejected, Ct));
        var url = await NewStore().CreateDownloadUrlAsync(TenantId, EmployeeId, own, Ct);

        Assert.NotNull(url);
        Assert.Equal([own], _uploads.Downloads);
    }

    /// <summary>Un Storage que rechaza la declaración al abrir: la política de Nómina es un subconjunto de la suya, así que por
    /// declaración no se llega ahí.</summary>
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
