using Modules.Projects.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 664: el archivo de una orden de compra del cliente sobre Storage. Es de dueño de sistema
/// <see cref="FileOwnerType.ClientPurchaseOrder"/> con el proyecto como dueño: un archivo de otro proyecto o empresa no existe.
/// </summary>
public sealed class ClientPurchaseOrderFilesTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeStorageSystemUploads _uploads = new();

    private ClientPurchaseOrderFiles NewFiles() => new(_uploads);

    [Fact]
    public async Task TheUploadIsOwnedByTheProject()
    {
        var session = await NewFiles().OpenUploadAsync(TenantId, ProjectId, "oc.pdf", "application/pdf", 182_044, Ct);

        var opened = Assert.Single(_uploads.Opens);
        Assert.Equal((TenantId, FileOwnerType.ClientPurchaseOrder, ProjectId), (opened.TenantId, opened.OwnerType, opened.OwnerId));
        Assert.Equal(("oc.pdf", "application/pdf", 182_044L, 10_485_760L), (opened.Name, opened.MimeType, opened.SizeBytes, opened.MaxSizeBytes));
        Assert.Equal(_uploads.Session.FileId, session.FileId);
        Assert.Equal(_uploads.Session.UploadUrl, session.UploadUrl);
        Assert.Equal(_uploads.Session.Headers, session.Headers);
    }

    [Fact]
    public async Task AFileOfAnotherProjectOrTenantIsNotFound()
    {
        var ofAnotherProject = _uploads.Seed(
            TenantId, FileOwnerType.ClientPurchaseOrder, Guid.CreateVersion7(), SystemUploadOutcome.Available, "application/pdf");
        var ofAnotherTenant = _uploads.Seed(
            Guid.CreateVersion7(), FileOwnerType.ClientPurchaseOrder, ProjectId, SystemUploadOutcome.Available, "application/pdf");

        foreach (var fileId in new[] { ofAnotherProject, ofAnotherTenant })
        {
            Assert.Equal(ClientPurchaseOrderFileState.NotFound, (await NewFiles().CompleteAsync(TenantId, ProjectId, fileId, Ct)).State);
            Assert.Null(await NewFiles().CreateDownloadUrlAsync(TenantId, ProjectId, fileId, Ct));
        }

        Assert.Empty(_uploads.Downloads);
    }

    [Fact]
    public async Task TheDownloadUrlKeepsItsEscaping()
    {
        var own = _uploads.Seed(
            TenantId, FileOwnerType.ClientPurchaseOrder, ProjectId, SystemUploadOutcome.Available, "application/pdf", name: "orden 1.pdf");
        _uploads.DownloadUrl = new Uri("https://r2.example.co/orden%201.pdf?X-Amz-Signature=ab%2Bc%3D");

        var url = await NewFiles().CreateDownloadUrlAsync(TenantId, ProjectId, own, Ct);

        Assert.Equal("https://r2.example.co/orden%201.pdf?X-Amz-Signature=ab%2Bc%3D", url!.AbsoluteUri);
    }
}
