using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Los enlaces de aprobación de las cotizaciones de proyecto (spec 2026-12-15 de envío). Todo método recibe el tenant: el aislamiento no
/// depende de que quien llama haya cargado antes la cotización, y un token de otra empresa no aparece. Al token se llega sólo por su
/// hash. Guardar es la unidad de trabajo del módulo, salvo <see cref="RevokeAsync"/> y <see cref="RecordViewAsync"/>.
/// </summary>
public interface IProjectApprovalLinkRepository
{
    /// <summary>El enlace de la empresa con ese hash del token, con rastreo (quien llama puede marcarlo aprobado), o <c>null</c>.</summary>
    Task<ProjectApprovalLink?> FindByTokenHashAsync(Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken);

    /// <summary>Lo mismo sin rastreo: la relectura tras una carrera y la consulta pública, que no escriben.</summary>
    Task<ProjectApprovalLink?> FindUntrackedByTokenHashAsync(
        Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken);

    /// <summary>Los enlaces de la cotización que aún no se revocaron (con rastreo): reenviar los cierra antes de emitir el nuevo.</summary>
    Task<IReadOnlyList<ProjectApprovalLink>> ListUnrevokedAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);

    void Add(ProjectApprovalLink link);

    /// <summary>Revoca el enlace en su propia sentencia, fuera de la unidad de trabajo: cuando el guardado que lo deshace cayó por una
    /// carrera, el enlace igual tiene que quedar cerrado. Idempotente; no toca un enlace de otra empresa.</summary>
    Task RevokeAsync(Guid tenantId, Guid linkId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Anota que el cliente abrió la página (spec 796) en su propia sentencia, fuera de la unidad de trabajo y sin tocar la
    /// cotización: la primera apertura se conserva y la última avanza con <see cref="ProjectApprovalLink.ViewPrecision"/>. No escribe
    /// sobre un enlace revocado, aprobado o de otra empresa.</summary>
    Task RecordViewAsync(Guid tenantId, Guid linkId, DateTimeOffset viewedAt, CancellationToken cancellationToken);

    /// <summary>Las aperturas del enlace sin revocar más reciente de cada cotización, por id de cotización, en una sola consulta.
    /// Una sin enlace así (un borrador, o una con el correo rechazado) no aparece.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectQuotationViews>> ListViewsAsync(
        Guid tenantId, IReadOnlyCollection<QuotationId> quotationIds, CancellationToken cancellationToken);
}

/// <summary>Cuándo abrió el cliente la página del último envío: la primera y la última vez, o nulos si nadie la abrió.</summary>
public sealed record ProjectQuotationViews(DateTimeOffset? FirstViewedAt, DateTimeOffset? LastViewedAt);
