using Modules.Storage.Domain;

namespace Modules.Storage.UnitTests;

/// <summary>
/// Spec 2026-12-12: los Excel exportados (saldos de WMS, clientes, productos y proveedores) se descargan sólo durante
/// <see cref="FileResource.ExportDownloadWindow"/>; pasado ese tiempo la fila sobrevive al objeto del bucket y la descarga responde
/// <c>storage.file.expired</c>.
/// </summary>
public sealed class ServerGeneratedExportExpiryTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(FileOwnerType.WmsExport)]
    [InlineData(FileOwnerType.CustomerExport)]
    [InlineData(FileOwnerType.ProductExport)]
    [InlineData(FileOwnerType.SupplierExport)]
    [InlineData(FileOwnerType.QuotationExport)]
    [InlineData(FileOwnerType.OrderExport)]
    public void AServerGeneratedExportExpiresAfterTwentyFourHours(FileOwnerType ownerType)
    {
        var file = FileOf(ownerType);

        file.EnsureNotExpired(Now.AddHours(24));

        var error = Assert.Throws<StorageDomainException>(() => file.EnsureNotExpired(Now.AddHours(24).AddSeconds(1)));
        Assert.Equal("storage.file.expired", error.Code);
    }

    [Fact]
    public void AnUploadedFileNeverExpires()
    {
        FileOf(FileOwnerType.User).EnsureNotExpired(Now.AddDays(30));
    }

    private static FileResource FileOf(FileOwnerType ownerType) =>
        FileResource.CreatePendingUpload(
            FileResourceId.New(), TenantId, TenantId, ownerType,
            "archivo.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", 2048,
            $"exports/tenants/{TenantId:N}/archivo", Now);
}
