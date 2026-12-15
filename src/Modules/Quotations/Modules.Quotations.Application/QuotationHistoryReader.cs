using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// La línea de tiempo de una cotización con los correos de sus autores, agrupada como la lee la pantalla (spec 2026-12-03). La
/// comparten el historial de noviembre (<see cref="ListQuotationHistoryHandler"/>) y el de la cotización de proyecto con plan
/// (spec 2026-12-15 §2): dos copias se desincronizarían y las dos pantallas contarían cosas distintas. Quien la llama ya autorizó
/// y ya aplicó sus guardas.
/// </summary>
internal static class QuotationHistoryReader
{
    public static async Task<IReadOnlyList<QuotationHistoryEntryDto>> ReadAsync(
        IQuotationRepository repository,
        IQuotationAdvisorLookup advisorLookup,
        Guid tenantId,
        QuotationId quotationId,
        CancellationToken cancellationToken)
    {
        var entries = await repository.ListHistoryAsync(tenantId, quotationId, cancellationToken);

        // Una consulta para todos los correos y no uno por entrada: un historial largo repite las
        // mismas dos o tres personas. El historial muestra el correo, no el nombre (D1).
        var memberIds = entries
            .Where(entry => entry.MemberId.HasValue)
            .Select(entry => entry.MemberId!.Value.Value)
            .Distinct()
            .ToArray();
        var advisors = memberIds.Length == 0
            ? new Dictionary<Guid, QuotationAdvisor>()
            : await advisorLookup.FindAsync(tenantId, memberIds, cancellationToken);

        // Un guardado con varias líneas deja una fila por línea: aquí se une en una sola entrada `Edited` (spec 2026-12-03).
        var rows = HistoryGrouping.Merge(
            entries.Select(entry => new HistoryGrouping.Row(
                entry.Id.Value, entry.EventType.ToString(), entry.EventAt, entry.MemberId?.Value, entry.Details)),
            QuotationHistoryEventType.Edited.ToString());

        return rows
            .Select(row => new QuotationHistoryEntryDto(
                row.Id,
                row.EventType,
                row.EventAt,
                row.MemberId,
                row.MemberId is { } memberId
                    ? advisors.GetValueOrDefault(memberId)?.Email
                    : null,
                row.Details))
            .ToArray();
    }
}
