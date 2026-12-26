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

    // El validador filtra casi todo; lo que pasa por él y Storage ve distinto sale en el campo, diciendo qué corregir.
    public static TheoryData<string, string, long, string, string> RejectedDeclarations => new()
    {
        { "a/b.pdf", "application/pdf", 10, "Name", "El nombre del archivo no puede llevar barras ni rutas." },
        { new string('a', 261) + ".pdf", "application/pdf", 10, "Name", "El nombre del archivo puede tener hasta 260 caracteres." },
        { "oc.exe", "application/pdf", 10, "Name", "Sube un PDF o una imagen (JPG, PNG o WEBP)." },
        { "oc.pdf", "image/png", 10, "MimeType", "El tipo del archivo no corresponde a su extensión." },
        { "oc.pdf", "application/pdf", 10_485_761, "SizeBytes", "El archivo debe pesar entre 1 byte y 10 MB." },
    };

    [Theory]
    [MemberData(nameof(RejectedDeclarations))]
    public async Task WhenStorageRejectsTheDeclarationItIs422OnItsField(
        string name, string mimeType, long sizeBytes, string field, string message)
    {
        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => NewFiles().OpenUploadAsync(TenantId, ProjectId, name, mimeType, sizeBytes, Ct));

        var failure = Assert.Single(error.Errors);
        Assert.Equal((field, message), (failure.PropertyName, failure.ErrorMessage));
        Assert.Empty(_uploads.Opens);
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

    // Los tres resultados sin archivo van seguidos en la llamada a Storage y son del mismo tipo: cruzarlos compila.
    [Theory]
    [InlineData(SystemUploadOutcome.ObjectMissing, ClientPurchaseOrderFileState.NotUploaded)]
    [InlineData(SystemUploadOutcome.Rejected, ClientPurchaseOrderFileState.Rejected)]
    [InlineData(SystemUploadOutcome.NotFound, ClientPurchaseOrderFileState.NotFound)]
    public async Task CompleteMapsTheOutcome(SystemUploadOutcome outcome, ClientPurchaseOrderFileState expected)
    {
        var fileId = _uploads.Seed(TenantId, FileOwnerType.ClientPurchaseOrder, ProjectId, outcome, "application/pdf");

        var file = await NewFiles().CompleteAsync(TenantId, ProjectId, fileId, Ct);

        Assert.Equal(new ClientPurchaseOrderFile(expected, null, null), file);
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
