using BuildingBlocks.Application;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record GetOrgChartQuery(Guid TenantId) : IQuery<OrgChartDto>;

public sealed record OrgChartHolderDto(Guid EmployeeId, string Name, string Site);

/// <param name="ReportsToId">No es el jefe guardado sino el ancestro visible más cercano (o nulo): un cargo archivado sin ocupantes no
/// viaja, y así la pantalla no tiene que conocer los ocultos para armar el árbol.</param>
/// <param name="Holders">Vacío (<c>[]</c>) es que nadie lo ocupa; nulo es que quien consulta no puede leer contratos, así que no se sabe.</param>
public sealed record OrgChartPositionDto(
    Guid Id,
    string Name,
    Guid? ReportsToId,
    int? ExamFrequencyMonths,
    bool Archived,
    long Version,
    IReadOnlyList<OrgChartHolderDto>? Holders);

public sealed record OrgChartDto(bool CanReadContract, IReadOnlyList<OrgChartPositionDto> Positions);

/// <summary>Un registro de cargo y lugar del contrato vigente de un empleado activo.</summary>
public sealed record OrgChartAssignment(
    EmployeeId EmployeeId, string FirstName, string LastName, PositionId PositionId, string SiteName, DateOnly EffectiveDate)
    : IEffectiveDated;

/// <summary>Lo que se lee de la base: todos los cargos del tenant, archivados incluidos, y los registros de quienes los ocupan.</summary>
public sealed record OrgChartSnapshot(IReadOnlyList<Position> Positions, IReadOnlyList<OrgChartAssignment> Assignments);

/// <summary>Lee el organigrama con un número fijo de consultas: no depende de cuántos cargos o personas haya.</summary>
public interface IOrgChartReader
{
    Task<OrgChartSnapshot> ReadAsync(Guid tenantId, CancellationToken cancellationToken);
}

public sealed class GetOrgChartHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IOrgChartReader reader)
    : IQueryHandler<GetOrgChartQuery, OrgChartDto>
{
    public async Task<OrgChartDto> HandleAsync(GetOrgChartQuery query, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, HrPermissions.EmployeeRead);

        var today = (await tenantClock.GetAsync(query.TenantId, cancellationToken)).Today;
        var snapshot = await reader.ReadAsync(query.TenantId, cancellationToken);

        return OrgChartComposer.Compose(snapshot, today, executionContext.HasPermission(HrPermissions.ContractRead));
    }
}
