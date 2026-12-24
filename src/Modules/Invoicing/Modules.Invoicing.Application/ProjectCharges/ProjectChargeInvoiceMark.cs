using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Marcar el Cobro con una factura que ya existe en el proveedor, lo que comparten emitir y resolver.</summary>
internal static partial class ProjectChargeInvoiceMark
{
    /// <summary>La factura ya existe: que el cobro no se pueda marcar no la deshace ni hace fallar la petición, y «Emitir» reintenta sólo la
    /// marca. El log lleva sólo el tipo de la excepción.</summary>
    public static async Task TryAsync(
        IInvoicingProjectCharges charges,
        ILogger logger,
        Guid tenantId,
        Guid projectId,
        Guid chargeId,
        Invoice row,
        CancellationToken cancellationToken)
    {
        try
        {
            await charges.MarkInvoicedAsync(tenantId, projectId, chargeId, row.Number!, row.CreatedAt, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogMarkFailed(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Marking the project charge failed ({ExceptionType}); its invoice stays saved.")]
    private static partial void LogMarkFailed(ILogger logger, string exceptionType);
}
