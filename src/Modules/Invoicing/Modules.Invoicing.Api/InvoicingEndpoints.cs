using Microsoft.AspNetCore.Routing;

namespace Modules.Invoicing.Api;

public static class InvoicingEndpoints
{
    // Sin rutas hasta la tarea 2.2: el módulo existe, y las de /invoicing/companies llegan con su persistencia.
    public static IEndpointRouteBuilder MapInvoicingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        return endpoints;
    }
}
