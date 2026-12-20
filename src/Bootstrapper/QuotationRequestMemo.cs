using Modules.Companies.Application;
using Modules.Companies.Domain;
using Modules.Customers.Application;
using Modules.Customers.Domain;

namespace Bootstrapper;

/// <summary>
/// El cliente y la empresa que leen, en un mismo request, los adaptadores de Quotations: el del cliente
/// (<see cref="QuotationCustomerLookup"/>), el de la empresa (<see cref="QuotationCompanyLookup"/>) y el de las
/// retenciones (<see cref="QuotationWithholdingLookup"/>).
/// <para>
/// Scoped a propósito: memoiza el agregado que lee, y el memo vive lo que el request. El composer pide el mismo cliente
/// dos o tres veces (<c>MunicipalWithholdingExplanation</c>, <c>MunicipalContexts</c>,
/// <c>QuotationDraftBuilder</c>), y en producción cada lectura en serie paga la red hasta la base. Antes sólo
/// <see cref="QuotationWithholdingLookup"/> tenía memo; el del cliente y el de la empresa iban al repositorio en cada
/// llamada, y la misma fila viajaba una vez por adaptador y por pregunta. El memo guarda la instancia que devolvió
/// el repositorio, no una copia, así que ve lo que el mismo scope le cambie. Nunca se cachea más allá del request.
/// </para>
/// </summary>
internal sealed class QuotationRequestMemo(ICustomerRepository customers, ICompanyRepository companies)
{
    private readonly Dictionary<(Guid TenantId, Guid CustomerId), Customer?> customerMemo = [];
    private readonly Dictionary<(Guid TenantId, Guid CompanyId), Company?> companyMemo = [];

    // Un id que no existe también se memoiza: preguntar otra vez en el mismo request daría lo mismo.
    public async Task<Customer?> FindCustomerAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken)
    {
        if (!customerMemo.TryGetValue((tenantId, customerId), out var customer))
        {
            customer = await customers.FindAsync(tenantId, new CustomerId(customerId), cancellationToken);
            customerMemo[(tenantId, customerId)] = customer;
        }

        return customer;
    }

    public async Task<Company?> FindCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        if (!companyMemo.TryGetValue((tenantId, companyId), out var company))
        {
            company = await companies.FindAsync(tenantId, new CompanyId(companyId), cancellationToken);
            companyMemo[(tenantId, companyId)] = company;
        }

        return company;
    }
}
