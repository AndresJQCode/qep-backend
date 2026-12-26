namespace Modules.Quotations.Application;

/// <summary>
/// Los días hábiles de una empresa (spec 796). Quotations no referencia a Support ni a Tenancy en su regla de calendario, así que el
/// adaptador vive en Bootstrapper y reutiliza el calendario que ya existe.
/// </summary>
public interface IQuotationsBusinessCalendar
{
    /// <summary>
    /// Por cada fecha, el <paramref name="days"/>-ésimo día hábil estrictamente después: lunes a viernes, sin los festivos
    /// nacionales cuando el país de la empresa es <c>CO</c>. El país se lee una vez por llamada.
    /// </summary>
    Task<IReadOnlyDictionary<DateOnly, DateOnly>> AddBusinessDaysAsync(
        Guid tenantId, IReadOnlyCollection<DateOnly> from, int days, CancellationToken cancellationToken);
}
