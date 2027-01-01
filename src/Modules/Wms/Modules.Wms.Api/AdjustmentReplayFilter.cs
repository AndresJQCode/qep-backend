using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// La repetición de <c>post</c> y de proponer devuelve el recibo de quien hizo la acción, tal cual lo vio
/// (<see cref="IdempotencyKeyFilter"/>): a quien repite sin <c>wms.stock.read</c> se le recortan las cantidades. Va delante del filtro
/// de idempotencia, para ver su respuesta. La primera ejecución no pasa por aquí: su DTO ya sale recortado del compositor.
/// </summary>
internal sealed class AdjustmentReplayFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var result = await next(context);
        // Sólo un recibo repetido es JSON ya armado.
        if (result is not ContentHttpResult { ResponseContent: { } receipt }
            || context.HttpContext.RequestServices.GetRequiredService<IExecutionContext>().HasPermission(WmsPermissions.StockRead))
        {
            return result;
        }

        var adjustment = JsonSerializer.Deserialize<AdjustmentDto>(receipt, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The stored receipt of an adjustment is empty.");
        return Results.Ok(adjustment.WithoutCountedQuantities());
    }
}
