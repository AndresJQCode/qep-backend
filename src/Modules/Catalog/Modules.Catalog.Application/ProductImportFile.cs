namespace Modules.Catalog.Application;

/// <summary>
/// El Excel subido a una ruta de importación de productos. <c>Content</c> es el stream del <c>IFormFile</c>, vivo mientras dura el
/// request. <c>FileName</c> vacío y <c>SizeInBytes</c> 0 son «no llegó archivo» (<c>catalog.import.file_required</c>). El tenant no
/// entra: es el alcance de la autorización, no un dato del archivo.
/// </summary>
public sealed record ProductImportFile(string FileName, long SizeInBytes, Stream Content);
