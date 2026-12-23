using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Companies.Application;

namespace Modules.Companies.Api;

public static class CompanyEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded company version is required.";

    private static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, IfMatchRequired);

    public static IEndpointRouteBuilder MapCompanyEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Tenant en la ruta, como catalog, storage y tenancy. El consumidor llamaba a
        // `/api/v1/companies` sin el tenant; esas rutas eran especulativas y nunca existieron —
        // exactamente lo que le paso a `/api/v1/catalog/*` hasta que se realineo el 2026-08-15.
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/companies")
            .WithTags("Companies");

        group.MapGet("/", ListCompaniesAsync)
            .RequireAuthorization(CompaniesPermissions.CompanyRead)
            .Produces<CompaniesResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{companyId:guid}", GetCompanyAsync)
            .RequireAuthorization(CompaniesPermissions.CompanyRead)
            .Produces<CompanyResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", CreateCompanyAsync)
            .RequireAuthorization(CompaniesPermissions.CompanyManage)
            .Accepts<CreateCompanyRequest>("application/json")
            .Produces<CompanyResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{companyId:guid}", UpdateCompanyAsync)
            .RequireAuthorization(CompaniesPermissions.CompanyManage)
            .Accepts<UpdateCompanyRequest>("application/json")
            .Produces<CompanyResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{companyId:guid}/deactivate", DeactivateCompanyAsync)
            .RequireAuthorization(CompaniesPermissions.CompanyManage)
            .Produces<CompanyResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // La vuelta de deactivate. Verbo dedicado y no un isActive editable en el PUT: un booleano
        // dejaria el cambio de estado sin evento de auditoria propio y sin invariante que lo
        // custodie. Sin permiso nuevo — activar es administrar.
        group.MapPost("/{companyId:guid}/activate", ActivateCompanyAsync)
            .RequireAuthorization(CompaniesPermissions.CompanyManage)
            .Produces<CompanyResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Borrado en duro, y no el mismo caso que desactivar: desactivar conserva la empresa y su
        // historia, borrar es para la que se cargó por error y nadie usó todavía. Sin permiso
        // propio: borrar es administrar, el mismo criterio con el que deactivate tampoco estrena
        // uno.
        //
        // El 422 es el caso que hace falta declarar: una empresa que otro registro referencia no
        // se puede borrar. Hoy ningún módulo la referencia —Quotes no existe—, así que ese status
        // todavía no se alcanza por HTTP; queda declarado porque la clave foránea que lo produzca
        // llega con el módulo que la cree, no con un cambio acá.
        group.MapDelete("/{companyId:guid}", DeleteCompanyAsync)
            .RequireAuthorization(CompaniesPermissions.CompanyManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> ListCompaniesAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        string? name = null,
        string? taxId = null,
        string? status = null)
    {
        var companies = await dispatcher.QueryAsync(
            new ListCompaniesQuery(
                tenantId, search, name, taxId, CompanyStatusFilterParser.Parse(status)),
            cancellationToken);

        return Results.Ok(new CompaniesResponse(companies.Select(ToListItem).ToArray()));
    }

    private static async Task<IResult> GetCompanyAsync(
        Guid tenantId,
        Guid companyId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var company = await dispatcher.QueryAsync(
            new GetCompanyQuery(tenantId, companyId),
            cancellationToken);

        return Results.Ok(ToResponse(company));
    }

    private static async Task<IResult> CreateCompanyAsync(
        Guid tenantId,
        CreateCompanyRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var company = await dispatcher.SendAsync(
            new CreateCompanyCommand(
                tenantId,
                request.Name,
                request.BankAccounts,
                request.TaxId,
                request.Country,
                request.DocumentType,
                request.CityId,
                request.CityName,
                request.Phone,
                request.Email,
                request.Address,
                request.WithholdingTaxRateIds,
                request.ChargesVat,
                request.RegionId),
            cancellationToken);

        return Results.Created(
            $"/api/v1/tenants/{tenantId}/companies/{company.Id}",
            ToResponse(company));
    }

    private static async Task<IResult> UpdateCompanyAsync(
        Guid tenantId,
        Guid companyId,
        UpdateCompanyRequest request,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        // El If-Match es obligatorio: sin él, la última escritura gana (tarjeta gXTzsqKn). El 428 y el 412 los arma el manejador central.
        var expectedVersion = RequireVersion(httpContext);
        var company = await dispatcher.SendAsync(
            new UpdateCompanyCommand(
                tenantId,
                companyId,
                request.Name,
                request.BankAccounts,
                request.TaxId,
                request.Country,
                request.DocumentType,
                request.CityId,
                request.CityName,
                request.Phone,
                request.Email,
                request.Address,
                expectedVersion,
                request.WithholdingTaxRateIds,
                request.ChargesVat,
                request.RegionId),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{company.Version}\"";
        return Results.Ok(ToResponse(company));
    }

    private static async Task<IResult> DeactivateCompanyAsync(
        Guid tenantId,
        Guid companyId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var company = await dispatcher.SendAsync(
            new DeactivateCompanyCommand(tenantId, companyId),
            cancellationToken);

        return Results.Ok(ToResponse(company));
    }

    private static async Task<IResult> ActivateCompanyAsync(
        Guid tenantId,
        Guid companyId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var company = await dispatcher.SendAsync(
            new ActivateCompanyCommand(tenantId, companyId),
            cancellationToken);

        return Results.Ok(ToResponse(company));
    }

    private static async Task<IResult> DeleteCompanyAsync(
        Guid tenantId,
        Guid companyId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(
            new DeleteCompanyCommand(tenantId, companyId),
            cancellationToken);

        return Results.NoContent();
    }

    private static CompanyResponse ToResponse(CompanyDto company) => new(
        company.Id,
        company.Name,
        company.BankAccounts,
        company.TaxId,
        company.Country,
        company.DocumentType,
        company.IsActive,
        company.Phone,
        company.Email,
        company.Address,
        company.City,
        company.Department,
        company.CityName,
        company.CreatedAt,
        company.UpdatedAt,
        company.WithholdingTaxRates,
        company.ChargesVat,
        company.Region,
        company.Version);

    // Del detalle de cada cuenta la grilla recibe banco y numero, sin la moneda. Ver el porque
    // en CompanyListItemResponse.
    private static CompanyListItemResponse ToListItem(CompanyDto company) => new(
        company.Id,
        company.Name,
        company.BankAccounts.Select(account => account.AccountNumber).ToArray(),
        company.BankAccounts
            .Select(account => new CompanyListBankAccount(account.BankName, account.AccountNumber))
            .ToArray(),
        company.TaxId,
        company.Country,
        company.DocumentType,
        company.Phone,
        company.City?.Name ?? company.CityName ?? string.Empty,
        company.IsActive,
        company.ChargesVat);
}
