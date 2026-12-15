using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Modules.Invoicing.Infrastructure;

public static class InvoicingInfrastructureExtensions
{
    // Vacío hasta la tarea 2.2, que trae el DbContext, el repositorio y la unidad de trabajo.
    public static IServiceCollection AddInvoicingInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        return services;
    }
}
