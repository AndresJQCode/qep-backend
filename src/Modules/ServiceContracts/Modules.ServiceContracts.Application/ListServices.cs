using BuildingBlocks.Application;
using FluentValidation;
using Modules.ServiceContracts.Domain;
using Modules.Tenancy.Application;

namespace Modules.ServiceContracts.Application;

/// <summary>
/// <c>Status</c> es <c>active | paused | cancelled | all</c>, sin distinguir mayúsculas (spec §4); el endpoint manda
/// <c>active</c> si el cliente no lo pidió.
/// </summary>
public sealed record ListServicesQuery(
    Guid TenantId,
    Guid? CustomerId,
    string Status,
    string? Search,
    int Page,
    int PageSize)
    : IQuery<ServicePageDto>
{
    public const string DefaultStatus = "active";

    public const int DefaultPageSize = 25;

    public const int MaxPageSize = 100;

    /// <summary>La última página cuyo desplazamiento (<c>(page - 1) * pageSize</c>) cabe en un <c>int</c> con el tamaño máximo. Una mayor
    /// se rechaza: sin el tope el producto se desborda.</summary>
    public const int MaxPage = int.MaxValue / MaxPageSize;
}

public sealed class ListServicesValidator : AbstractValidator<ListServicesQuery>
{
    public ListServicesValidator()
    {
        RuleFor(query => query.Status)
            .Must(status => ListServicesHandler.TryParseStatus(status, out _))
            .WithMessage("Status must be active, paused, cancelled or all.");
        RuleFor(query => query.Page).InclusiveBetween(1, ListServicesQuery.MaxPage);
        RuleFor(query => query.PageSize).InclusiveBetween(1, ListServicesQuery.MaxPageSize);
    }
}

/// <summary>
/// La lista va por <c>customer.name</c> y luego <c>name</c> (spec §4). El nombre del cliente vive en el esquema de Customers, así
/// que el repositorio trae los servicios filtrados sin paginar, el handler ordena con los nombres que resuelve
/// <see cref="IServiceContractsCustomerLookup"/> y corta la página en memoria (ruling de la Tarea 4: los servicios por tenant son pocos
/// en la fase 1; si crecen, se denormaliza el nombre del cliente).
/// </summary>
public sealed class ListServicesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IServiceContractsCustomerLookup customers,
    IServiceContractRepository services,
    IChargeRepository charges,
    ServiceDetailComposer composer,
    IValidator<ListServicesQuery> validator)
    : IQueryHandler<ListServicesQuery, ServicePageDto>
{
    /// <summary>Null en <paramref name="status"/> de salida es «todos».</summary>
    internal static bool TryParseStatus(string? text, out ServiceContractStatus? status)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "active":
                status = ServiceContractStatus.Active;
                return true;
            case "paused":
                status = ServiceContractStatus.Paused;
                return true;
            case "cancelled":
                status = ServiceContractStatus.Cancelled;
                return true;
            case "all":
                status = null;
                return true;
            default:
                status = null;
                return false;
        }
    }

    public async Task<ServicePageDto> HandleAsync(ListServicesQuery query, CancellationToken cancellationToken)
    {
        await ServiceContractsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ServiceContractsPermissions.Read, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        if (!TryParseStatus(query.Status, out var status))
        {
            throw new InvalidOperationException($"Status '{query.Status}' passed validation but is not a service status.");
        }

        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var customerIdsBySearch = search is null
            ? null
            : await customers.SearchIdsAsync(query.TenantId, search, cancellationToken);
        var filtered = await services.ListAllAsync(
            new ServiceContractQuery(query.TenantId, query.CustomerId, status, search, customerIdsBySearch, 1, int.MaxValue),
            cancellationToken);

        var customerRefs = (await customers.FindManyAsync(
                query.TenantId, filtered.Select(service => service.CustomerId).Distinct().ToArray(), cancellationToken))
            .ToDictionary(customer => customer.Id, customer => new CustomerRefDto(customer.Id, customer.Name, customer.PhoneE164, customer.Email, customer.BusinessName));

        // Invariante y con desempates: el orden no depende de la cultura del servidor ni de la base, y paginar es estable. Un
        // cliente que ya no resuelve (nombre vacío) va primero, junto, en vez de desaparecer de la lista.
        var ordered = filtered
            .OrderBy(service => customerRefs.TryGetValue(service.CustomerId, out var customer) ? customer.Name : string.Empty, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(service => service.Name, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(service => service.Id.Value)
            .ToList();
        var page = ordered.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList();

        var items = await composer.ComposeSummariesAsync(query.TenantId, page, customerRefs, cancellationToken);

        var summary = await SummarizeAsync(query.TenantId, cancellationToken);

        return new ServicePageDto(items, ordered.Count, query.Page, query.PageSize, summary);
    }

    /// <summary>
    /// El tenant entero: no usa <c>filtered</c>, que viene con los filtros de la lista. Lo vencido sale de
    /// <see cref="IChargeRepository.SummaryAsync"/> con la misma «hoy» que usa la bandeja de cobros. <c>Paused</c> y <c>Cancelled</c>
    /// no entran en el valor mensual porque no generan cobros.
    /// </summary>
    private async Task<ServiceSummaryDto> SummarizeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var today = (await tenantClock.GetAsync(tenantId, cancellationToken)).Today;
        var chargeSummary = await charges.SummaryAsync(tenantId, today, cancellationToken);
        var activeTotals = await services.ActiveTotalsAsync(tenantId, cancellationToken);

        var monthlyValue = activeTotals
            .GroupBy(total => total.Currency)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new CurrencyAmountDto(
                group.Key, BillingCycles.MonthlyValue(group.Select(total => (total.Cycle, total.Price)))))
            .ToList();

        return new ServiceSummaryDto(
            activeTotals.Sum(total => total.Count),
            chargeSummary.OverdueCount,
            chargeSummary.OverdueAmountByCurrency,
            monthlyValue);
    }
}
