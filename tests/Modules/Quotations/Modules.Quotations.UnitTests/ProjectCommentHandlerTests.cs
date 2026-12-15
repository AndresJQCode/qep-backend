using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Los comentarios de la cotización de proyecto con plan y sus adjuntos (spec 2026-12-15 §2): lo que se declara antes de subir y
/// los archivos que un comentario puede nombrar. Sólo se doblan los puertos del módulo, como en las pruebas vecinas.
/// </summary>
public sealed class ProjectCommentHandlerTests
{
    // Cada declaración fuera de forma se marca en su propio campo (el validador da el campo; Storage vuelve a revisar la
    // declaración). Los 10 MB son el tope de ProjectCommentAttachmentRules.
    [Theory]
    [InlineData("virus.exe", "application/octet-stream", 1000L, "Name")]
    [InlineData("../acta.pdf", "application/pdf", 1000L, "Name")]
    [InlineData("foto.png", "application/pdf", 1000L, "MimeType")]
    [InlineData("acta.pdf", "application/pdf", 0L, "SizeBytes")]
    [InlineData("acta.pdf", "application/pdf", 10_485_761L, "SizeBytes")]
    public void OpeningAnUploadOutOfShapeIsAValidationErrorOnItsField(
        string name, string mimeType, long sizeBytes, string field)
    {
        var result = new OpenProjectCommentAttachmentValidator().Validate(
            new ProjectCommentAttachmentRequest(name, mimeType, sizeBytes));

        Assert.False(result.IsValid);
        Assert.Equal([field], result.Errors.Select(error => error.PropertyName).Distinct());
    }

    [Theory]
    [InlineData("acta.pdf", "application/pdf", 1L)]
    [InlineData("foto.JPG", "image/jpg", 10_485_760L)]
    [InlineData("captura.webp", "image/webp", 2048L)]
    public void ADeclarationThatFitsTheRulesPasses(string name, string mimeType, long sizeBytes)
    {
        var result = new OpenProjectCommentAttachmentValidator().Validate(
            new ProjectCommentAttachmentRequest(name, mimeType, sizeBytes));

        Assert.True(result.IsValid);
    }
}
