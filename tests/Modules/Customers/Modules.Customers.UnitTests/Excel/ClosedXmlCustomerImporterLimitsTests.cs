using System.IO.Compression;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure.Excel;

namespace Modules.Customers.UnitTests.Excel;

/// <summary>
/// Tarjeta gXTzsqKn, caso 3: el importador de clientes no le entrega a ClosedXML nada que no haya medido antes. Un .xlsx de 1 MB
/// comprimido puede ocupar más de 1,5 GB al abrirse; con un solo pod, eso tumba a todas las empresas.
/// </summary>
public sealed class ClosedXmlCustomerImporterLimitsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] ZipWithOneEntry(int entryBytes)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.SmallestSize);
            using var writer = entry.Open();
            writer.Write(new byte[entryBytes]);
        }

        return stream.ToArray();
    }

    // Comprime a unos pocos KB, pero descomprimido pasa el tope de 40 MB: se rechaza sin abrir el libro.
    [Fact]
    public void AnInflatedWorkbookIsRejectedAsTooLargeBeforeOpeningIt()
    {
        var file = ZipWithOneEntry(41 * 1024 * 1024);
        Assert.True(file.Length < 1024 * 1024, "the fixture must be small compressed");

        var error = Assert.Throws<CustomersDomainException>(() => new ClosedXmlCustomerImporter().Parse(new MemoryStream(file), Ct));

        Assert.Equal("customers.import.file_too_large", error.Code);
    }

    [Fact]
    public void AnUploadOverTheCompressedLimitIsRejectedAsTooLarge()
    {
        var error = Assert.Throws<CustomersDomainException>(
            () => new ClosedXmlCustomerImporter().Parse(new MemoryStream(new byte[(10 * 1024 * 1024) + 1]), Ct));

        Assert.Equal("customers.import.file_too_large", error.Code);
    }

    // Un zip con más entradas de las que tiene un .xlsx no es una hoja: queda como cualquier archivo que no sirve («sin las columnas»).
    [Fact]
    public void AZipWithTooManyEntriesIsNotAWorkbook()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index <= 100; index++)
            {
                zip.CreateEntry($"xl/part{index}.xml");
            }
        }

        var file = new ClosedXmlCustomerImporter().Parse(new MemoryStream(stream.ToArray()), Ct);

        Assert.False(file.HasExpectedColumns);
    }
}
