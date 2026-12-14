using Modules.Companies.Domain;

namespace Modules.Companies.Application;

// 422 por el mapeo central (ApiExceptionHandler), como lo responde ya el camino de la llave foránea en CompaniesUnitOfWork: un mismo
// código con dos status según qué tabla lo frenó obligaría a la pantalla a manejar los dos. Mismo patrón que ProductInUse de Catalog.
internal static class CompanyInUse
{
    public const string Code = "companies.company.in_use";

    public static CompaniesDomainException Create() =>
        new(Code, "The company is used by other records: deactivate it instead of deleting it.");
}
