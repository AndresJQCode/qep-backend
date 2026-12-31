namespace Modules.Hr.Domain;

public sealed record DocumentRef(Guid FileId, string FileName)
{
    /// <summary>El tope de Storage (<c>FileUploadPolicy</c>) y el de las columnas que guardan el nombre de un PDF de Hr.</summary>
    public const int FileNameMaxLength = 260;
}
