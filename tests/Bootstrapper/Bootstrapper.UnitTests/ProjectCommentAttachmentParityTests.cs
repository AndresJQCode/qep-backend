using Modules.Quotations.Domain;
using Modules.Storage.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2: los tipos y los topes de los adjuntos de un comentario de la cotización de proyecto son un subconjunto de los
/// de Storage. Quotations no ve a Storage (<c>QuotationsLayerTests</c>), así que <see cref="ProjectCommentAttachmentRules"/> lleva su
/// lista; esta prueba, que ve los dos módulos, exige que cada extensión y cada tipo los acepte <see cref="FileUploadPolicy"/>. Quotations
/// puede aceptar menos, nunca más: un tipo que Storage no acepta respondería 422 al abrir aunque el validador lo deje pasar.
/// </summary>
public sealed class ProjectCommentAttachmentParityTests
{
    [Fact]
    public void EveryProjectCommentTypeIsAcceptedByStorage()
    {
        var storage = FileUploadPolicy.AllowedMimeTypesByExtension;

        foreach (var (extension, mimeTypes) in ProjectCommentAttachmentRules.AllowedMimeTypesByExtension)
        {
            Assert.True(storage.ContainsKey(extension), $"Storage does not accept '{extension}'.");
            Assert.All(mimeTypes, mime => Assert.Contains(mime, storage[extension], StringComparer.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void TheProjectCommentLimitsFitInsideStorage()
    {
        Assert.True(ProjectCommentAttachmentRules.MaxSizeBytes <= FileUploadPolicy.MaxSizeBytes);
        // El tope del nombre es el de FileUploadPolicy y el de la columna name de storage.file_resources.
        Assert.Equal(260, ProjectCommentAttachmentRules.NameMaxLength);
    }
}
