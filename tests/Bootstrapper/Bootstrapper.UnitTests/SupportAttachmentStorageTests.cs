using Microsoft.EntityFrameworkCore;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Support.Application;
using Modules.Support.Infrastructure.Persistence;

namespace Bootstrapper.UnitTests;

/// <summary>Los adjuntos del formulario público de Soporte sobre Storage: el par <c>(SupportTicket, uploadKey)</c> ata la subida a quien la
/// abrió. Completar no toca la base de Soporte.</summary>
public sealed class SupportAttachmentStorageTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid UploadKey = Guid.CreateVersion7();

    private readonly FakeStorageSystemUploads _uploads = new();

    private SupportAttachmentStorage NewStorage() => new(
        _uploads,
        new SupportDbContext(new DbContextOptionsBuilder<SupportDbContext>().UseNpgsql("Host=localhost;Database=unused").Options));

    [Theory]
    [InlineData(SystemUploadOutcome.Available, SupportAttachmentCompletion.Available)]
    [InlineData(SystemUploadOutcome.Rejected, SupportAttachmentCompletion.Rejected)]
    [InlineData(SystemUploadOutcome.ObjectMissing, SupportAttachmentCompletion.NotUploaded)]
    [InlineData(SystemUploadOutcome.NotFound, SupportAttachmentCompletion.NotFound)]
    public async Task EveryOutcomeKeepsItsAnswer(SystemUploadOutcome outcome, SupportAttachmentCompletion expected)
    {
        var fileId = _uploads.Seed(TenantId, FileOwnerType.SupportTicket, UploadKey, outcome, "application/pdf");

        Assert.Equal(expected, await NewStorage().CompleteAsync(TenantId, fileId, UploadKey, TestContext.Current.CancellationToken));
    }
}
