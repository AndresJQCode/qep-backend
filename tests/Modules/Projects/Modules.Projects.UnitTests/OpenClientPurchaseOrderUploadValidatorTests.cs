using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>El validador de <c>POST …/purchase-orders/files</c> (tarjeta 664): lo que se rechaza antes de abrir la subida.</summary>
public sealed class OpenClientPurchaseOrderUploadValidatorTests
{
    private static readonly OpenClientPurchaseOrderUploadValidator Validator = new();

    [Theory]
    [InlineData(null, "application/pdf", 10, "Name")]
    [InlineData("   ", "application/pdf", 10, "Name")]
    [InlineData("oc.docx", "application/pdf", 10, "Name")]
    [InlineData("oc", "application/pdf", 10, "Name")]
    [InlineData("oc.pdf", null, 10, "MimeType")]
    [InlineData("oc.pdf", "image/png", 10, "MimeType")]
    [InlineData("oc.png", "application/pdf", 10, "MimeType")]
    [InlineData("oc.pdf", "application/pdf", 0, "SizeBytes")]
    [InlineData("oc.pdf", "application/pdf", -1, "SizeBytes")]
    [InlineData("oc.pdf", "application/pdf", 10_485_761, "SizeBytes")]
    public void EachBadDeclarationMarksItsField(string? name, string? mimeType, long sizeBytes, string field) =>
        Assert.Equal(
            field,
            Assert.Single(Validator.Validate(new OpenClientPurchaseOrderUploadRequest(name!, mimeType!, sizeBytes)).Errors).PropertyName);

    [Theory]
    [InlineData("oc.pdf", "application/pdf", 1)]
    [InlineData("OC.JPEG", "IMAGE/JPEG", 10_485_760)]
    [InlineData("oc.jpg", "image/jpeg", 10)]
    [InlineData("oc.webp", "image/webp", 10)]
    public void AnAllowedDeclarationPasses(string name, string mimeType, long sizeBytes) =>
        Assert.True(Validator.Validate(new OpenClientPurchaseOrderUploadRequest(name, mimeType, sizeBytes)).IsValid);
}
