using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Modules.Storage.UnitTests;

/// <summary>
/// La URL pública de una variante (la miniatura) sale de Storage y no se arma en otro módulo: el
/// esquema de claves públicas es de Storage (spec 2026-12-03 miniaturas-producto, D-3).
/// </summary>
public sealed class FilePublicUrlsTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void APublishedFileWithTheVariantHasItsPublicUrl()
    {
        var file = Image(withThumbnail: true, publish: true);

        var url = FilePublicUrls.VariantUrlOf(file, FilePublicUrls.ThumbnailVariant, new RecordingPublicObjectStorage());

        Assert.Equal(
            $"{RecordingPublicObjectStorage.BaseUrl}/tenants/{TenantId:N}/media/{file.Id.Value:N}/variants/thumbnail.webp",
            url);
    }

    [Fact]
    public void AnUnpublishedFileHasNoVariantUrl()
    {
        var file = Image(withThumbnail: true, publish: false);

        Assert.Null(FilePublicUrls.VariantUrlOf(file, FilePublicUrls.ThumbnailVariant, new RecordingPublicObjectStorage()));
    }

    [Fact]
    public void APublishedFileWithoutTheVariantHasNoUrl()
    {
        var file = Image(withThumbnail: false, publish: true);

        Assert.Null(FilePublicUrls.VariantUrlOf(file, FilePublicUrls.ThumbnailVariant, new RecordingPublicObjectStorage()));
    }

    [Fact]
    public void WithoutAPublicBucketThereIsNoVariantUrl()
    {
        var file = Image(withThumbnail: true, publish: true);

        Assert.Null(FilePublicUrls.VariantUrlOf(file, FilePublicUrls.ThumbnailVariant, new UnconfiguredPublicObjectStorage()));
        Assert.Null(FilePublicUrls.VariantUrlOf(file, FilePublicUrls.ThumbnailVariant, null));
    }

    private static FileResource Image(bool withThumbnail, bool publish)
    {
        var id = FileResourceId.New();
        var file = FileResource.CreatePendingUpload(
            id, TenantId, Guid.CreateVersion7(), FileOwnerType.User, "portada.png",
            "image/png", 1024, $"staging/{id.Value:N}", Now);
        file.CompleteUpload("checksum", 1024, Now);
        if (withThumbnail)
        {
            file.AddVariant(
                FilePublicUrls.ThumbnailVariant, $"files/{id.Value:N}/variants/thumbnail.webp", "image/webp", 320, 200, 4096);
        }

        file.MarkClean(Now);
        if (publish)
        {
            file.Publish($"tenants/{TenantId:N}/media/{id.Value:N}/original.png", Now);
        }

        return file;
    }
}
