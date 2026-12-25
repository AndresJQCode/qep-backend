using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>Un envío que todavía puede tener un aviso (spec 796): su enlace, cuándo salió, hasta cuándo vale y cuáles avisos no
/// han salido.</summary>
public sealed record ProjectFollowUpCandidate(
    Guid LinkId, Guid QuotationId, DateTimeOffset SentAt, DateOnly? ValidUntil, bool AwaitingReplyPending, bool ExpiringPending);

/// <summary>Un aviso que toca hoy. <paramref name="Today"/> es el día de la empresa con que se decidió, para releer con el mismo.</summary>
public sealed record ProjectFollowUpDue(
    Guid TenantId, Guid LinkId, Guid QuotationId, DateTimeOffset SentAt, DateOnly Today, ProjectFollowUpNotice Notice);

/// <summary>
/// Lo que el barrido del seguimiento lee y marca (spec 796). Sin <c>tenantId</c> sólo en <see cref="ListTenantIdsAsync"/>, que
/// devuelve ids de empresa y nada más; el resto filtra por empresa.
/// </summary>
public interface IProjectQuotationFollowUpStore
{
    /// <summary>Las empresas con al menos un envío seguido al que le falta algún aviso.</summary>
    Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>Los envíos de la empresa que todavía pueden avisar, ordenados por el id del enlace. <paramref name="afterLinkId"/>
    /// es el último de la página anterior (<c>null</c> para la primera).</summary>
    Task<IReadOnlyList<ProjectFollowUpCandidate>> ListCandidatesAsync(
        Guid tenantId, Guid? afterLinkId, int take, CancellationToken cancellationToken);

    /// <summary>
    /// Marca el aviso como enviado sólo si no lo estaba y el envío lo sigue admitiendo. <c>true</c> significa que esta llamada ganó:
    /// es la que publica. Va dentro de la transacción de quien llama.
    /// </summary>
    Task<bool> TryMarkAsync(ProjectFollowUpDue due, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// De una página de envíos, los avisos que tocan (spec 796, R2). Todo se cuenta en días de la zona de la empresa: el del envío y
/// «hoy», que sale del instante que pasa quien llama. Es «hoy o después», así un día con el proceso apagado se recupera mientras la
/// cotización siga vigente. Sólo lee.
/// </summary>
public sealed class ProjectQuotationFollowUpReader(ITenantClock tenantClock, IQuotationsBusinessCalendar businessCalendar)
{
    public async Task<IReadOnlyList<ProjectFollowUpDue>> ListDueAsync(
        Guid tenantId, DateTimeOffset now, IReadOnlyList<ProjectFollowUpCandidate> page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Count == 0)
        {
            return [];
        }

        var zone = (await tenantClock.GetAsync(tenantId, cancellationToken)).TimeZone;
        var today = new TenantCalendar(now, zone).Today;
        var live = page
            .Where(candidate => candidate.ValidUntil is not { } validUntil || validUntil >= today)
            .Select(candidate => (Candidate: candidate, SentOn: new TenantCalendar(candidate.SentAt, zone).Today))
            .ToList();

        // El calendario se pide una vez por página y sólo con las fechas a las que les falta el aviso.
        var sentDays = live.Where(row => row.Candidate.AwaitingReplyPending).Select(row => row.SentOn).Distinct().ToList();
        var replyDueOn = sentDays.Count == 0
            ? new Dictionary<DateOnly, DateOnly>()
            : await businessCalendar.AddBusinessDaysAsync(
                tenantId, sentDays, ProjectQuotationFollowUp.AwaitingReplyBusinessDays, cancellationToken);

        var due = new List<ProjectFollowUpDue>();
        foreach (var (candidate, sentOn) in live)
        {
            if (candidate.AwaitingReplyPending && today >= replyDueOn[sentOn])
            {
                due.Add(Due(candidate, ProjectFollowUpNotice.AwaitingReply));
            }

            if (candidate is { ExpiringPending: true, ValidUntil: { } validUntil }
                && today >= ProjectQuotationFollowUp.ExpiringDueOn(sentOn, validUntil))
            {
                due.Add(Due(candidate, ProjectFollowUpNotice.Expiring));
            }
        }

        return due;

        ProjectFollowUpDue Due(ProjectFollowUpCandidate candidate, ProjectFollowUpNotice notice) =>
            new(tenantId, candidate.LinkId, candidate.QuotationId, candidate.SentAt, today, notice);
    }
}

/// <summary>
/// Publica un aviso una sola vez (spec 796, CA-2 y R3): la marca en el enlace y el evento se confirman juntos o ninguno. La marca es
/// condicional, así que con dos réplicas sólo gana una. Después de ganarla relee la cotización: si ya no espera al cliente suelta la
/// transacción, y la marca no queda. El líder del aviso es el de esa lectura. No escribe historial ni auditoría, ni escribe al cliente.
/// </summary>
public sealed class ProjectQuotationFollowUpNotifier(
    IProjectQuotationFollowUpStore store,
    IQuotationRepository quotations,
    IQuotationLifecycleEventPublisher publisher,
    IQuotationsUnitOfWork unitOfWork)
{
    /// <summary><c>true</c> si esta llamada publicó el aviso.</summary>
    public async Task<bool> NotifyAsync(ProjectFollowUpDue due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!await store.TryMarkAsync(due, now, cancellationToken))
        {
            return false;
        }

        var quotation = await quotations.FindUntrackedAsync(due.TenantId, new QuotationId(due.QuotationId), cancellationToken);
        if (quotation is null || !quotation.IsWaitingForClient(due.Today))
        {
            return false;
        }

        if (due.Notice == ProjectFollowUpNotice.AwaitingReply)
        {
            publisher.PublishProjectAwaitingReply(quotation, due.LinkId, due.SentAt, now);
        }
        else
        {
            publisher.PublishProjectExpiring(quotation, due.LinkId, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
