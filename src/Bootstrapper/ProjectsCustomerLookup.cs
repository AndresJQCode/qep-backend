using Microsoft.EntityFrameworkCore;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure.Persistence;
using Modules.Projects.Application;

namespace Bootstrapper;

/// <summary>
/// Los clientes vistos desde Projects, sobre <c>customers.customers</c>. Vive acá y no en ninguno de los dos módulos, mismo criterio que
/// <see cref="LoansCustomerLookup"/>: Projects guarda el cliente como id suelto y foto del nombre, y el composition root es el único
/// lugar donde ese cruce es legítimo. Proyecta sólo <c>Id</c>, <c>Name</c>, <c>IsActive</c>, la identificación y <c>Email</c> (LINQ sobre el modelo de Customers, no SQL
/// por nombre de columna).
///
/// No decide nada: devuelve el inactivo tal cual y que cuente como no encontrado lo decide el caso de uso (mismo criterio que
/// <see cref="ProjectsQuotationSource"/>). Un cliente de otro tenant no se alcanza por el filtro de <c>TenantId</c>.
/// </summary>
internal sealed class ProjectsCustomerLookup(CustomersDbContext customers) : IProjectsCustomerLookup
{
    public async Task<ProjectsCustomerFacts?> FindAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken)
    {
        var id = new CustomerId(customerId);
        var row = await customers.Customers.AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.Id == id)
            .Select(customer => new Row(
                customer.Id, customer.Name, customer.IsActive, customer.IdentificationType, customer.IdentificationNumber,
                customer.Email))
            .SingleOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new ProjectsCustomerFacts(
                row.Id.Value, row.Name, row.IsActive, row.IdentificationType?.ToWireValue(), row.IdentificationNumber,
                row.Email);
    }

    private sealed record Row(
        CustomerId Id, string Name, bool IsActive, IdentificationType? IdentificationType, string? IdentificationNumber,
        string? Email);
}
