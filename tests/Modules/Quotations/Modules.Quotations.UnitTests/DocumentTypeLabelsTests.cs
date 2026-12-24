using BuildingBlocks.Domain.Identification;

namespace Modules.Quotations.UnitTests;

public sealed class DocumentTypeLabelsTests
{
    [Theory]
    [InlineData("NIT", "NIT")]
    [InlineData("CC", "CC")]
    [InlineData("CE", "CE")]
    [InlineData("PASAPORTE", "Pasaporte")]
    [InlineData("NIF", "NIF")]
    [InlineData("NIE", "NIE")]
    [InlineData("TAX_ID", "Identificación tributaria")]
    [InlineData("CED_FIS", "Cédula física")]
    [InlineData("DIMEX", "DIMEX")]
    [InlineData("CED_JUR", "Cédula jurídica")]
    [InlineData(null, "NIT")]
    [InlineData("XYZ", "XYZ")]
    [InlineData("", "")]
    public void LabelsTheDocumentByItsWireCode(string? wire, string expected) =>
        Assert.Equal(expected, DocumentTypeLabels.For(wire));
}
