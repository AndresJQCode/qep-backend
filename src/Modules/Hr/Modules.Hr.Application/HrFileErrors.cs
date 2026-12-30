using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// Pone un error <c>hr.file.*</c> en el campo del archivo que lo causó: el mismo código y mensaje, con el mapa <c>errors</c>. Sirve
/// cuando una escritura lleva más de un PDF y el formulario tiene que saber cuál marcar (spec 952: el alta, con el del contrato y la
/// hoja de vida). Cualquier otra excepción pasa intacta.
/// </summary>
internal static class HrFileErrors
{
    public static async Task<T> OnFieldAsync<T>(string field, Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (HrDomainException exception) when (IsAboutTheFile(exception))
        {
            throw OnField(field, exception);
        }
    }

    public static async Task OnFieldAsync(string field, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (HrDomainException exception) when (IsAboutTheFile(exception))
        {
            throw OnField(field, exception);
        }
    }

    // hr.file.invalid no está: sólo sale al abrir una subida, nunca al guardar el archivo en un registro.
    private static bool IsAboutTheFile(HrDomainException exception) =>
        exception.Code is HrErrorCodes.FileNotFound or HrErrorCodes.FileRejected;

    private static HrDomainException OnField(string field, HrDomainException exception) => new(
        exception.Code,
        exception.Message,
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [field] =
            [
                exception.Code == HrErrorCodes.FileRejected
                    ? "El archivo no pasó la revisión de seguridad. Adjunta otro."
                    : "No encontramos el PDF. Vuelve a adjuntarlo.",
            ],
        });
}
