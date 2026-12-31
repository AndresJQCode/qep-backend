using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Api;

/// <summary>A quien no tiene <c>wms.stock.read</c>, el 422 <c>wms.stock.insufficient</c> no le dice cuánto queda (<c>available</c>):
/// si no, un confirm mayor que el saldo lo leería y el conteo dejaría de ser a ciegas. Con el permiso la respuesta no cambia.</summary>
internal sealed class StockQuantityVisibilityFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        try
        {
            return await next(context);
        }
        catch (StockInsufficientException exception) when (!context.HttpContext.RequestServices
            .GetRequiredService<IExecutionContext>().HasPermission(WmsPermissions.StockRead))
        {
            throw exception.WithoutAvailable();
        }
    }
}
