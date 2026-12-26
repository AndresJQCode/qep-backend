using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record ListQuotationHistoryQuery(Guid TenantId, Guid QuotationId)
    : IQuery<IReadOnlyList<QuotationHistoryEntryDto>>;

/// <summary>
/// Una entrada de la línea de tiempo de la cotización: quién, cuándo, qué tipo de operación y el
/// resumen de <b>qué</b> cambió (<see cref="QuotationChangeSummary"/>).
/// </summary>
/// <param name="MemberEmail">Resuelto contra Tenancy/Identity para toda la lista de una vez.
/// Null en <c>Expired</c> —lo dispara un job, no una persona— y también si la persona ya no es
/// miembro del tenant: <c>MemberId</c> es una referencia blanda entre módulos y una entrada
/// histórica tiene que poder leerse igual.</param>
/// <param name="Details">Resumen en texto de qué cambió. Null en las entradas anteriores a este
/// slice: se guardaba quién y cuándo, pero no qué. Una entrada <c>Edited</c> puede traer varias
/// líneas separadas por <c>\n</c>: un guardado con productos deja un renglón por cambio (spec
/// 2026-12-03, cronología agrupada). Por eso puede pasar de 500 caracteres y la pantalla tiene que
/// respetar los saltos de línea.</param>
public sealed record QuotationHistoryEntryDto(
    Guid Id,
    string EventType,
    DateTimeOffset EventAt,
    Guid? MemberId,
    string? MemberEmail,
    string? Details);

/// <summary>
/// US-17: "registro de quién creó o modificó la cotización y la fecha de cada operación". La
/// tabla existía desde el principio y se escribía en la misma transacción que cada mutación; lo
/// que faltaba era poder leerla.
/// </summary>
public sealed class ListQuotationHistoryHandler(
    IQuotationRepository repository,
    IQuotationAdvisorLookup advisorLookup,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : IQueryHandler<ListQuotationHistoryQuery, IReadOnlyList<QuotationHistoryEntryDto>>
{
    public async Task<IReadOnlyList<QuotationHistoryEntryDto>> HandleAsync(
        ListQuotationHistoryQuery query,
        CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, query.TenantId, QuotationsPermissions.QuotationRead);

        // Sólo el encabezado, para las guardas de módulo y de proyecto. Un id que no existe sigue respondiendo un historial vacío.
        if (await repository.FindHeaderAsync(query.TenantId, new QuotationId(query.QuotationId), cancellationToken)
            is { } header)
        {
            await ProjectModuleGuard.EnsureAsync(tenantModules, query.TenantId, header.Kind, cancellationToken);
            ProjectQuotationGuard.EnsureNotProject(header);
        }

        return await QuotationHistoryReader.ReadAsync(
            repository, advisorLookup, query.TenantId, new QuotationId(query.QuotationId), cancellationToken);
    }
}
