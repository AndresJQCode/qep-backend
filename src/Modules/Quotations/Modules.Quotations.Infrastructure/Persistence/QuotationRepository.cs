using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

internal sealed partial class QuotationRepository(QuotationsDbContext dbContext, ILogger<QuotationRepository> logger)
    : IQuotationRepository
{
    // Tarjeta 604 (spec 2026-12-22 §2.5): las cotizaciones eliminadas (borrado lógico) no existen para ningún lector del
    // repositorio. Toda consulta parte de aquí, salvo FindByExternalKeyAsync (la idempotencia de un agente de IA tiene que
    // verlas: si no, el reintento chocaría con IX_quotations_tenant_external_key y caería en un 500) y los escritores.
    private IQueryable<Quotation> Live => dbContext.Quotations.Where(quotation => quotation.DeletedAt == null);

    // Con tracking a proposito: los llamadores mutan el agregado y dependen de la unidad de
    // trabajo para persistirlo. El Include es obligatorio por dos razones, no solo una: sin el,
    // Items llega vacio en cada lectura, y sin las lineas viejas en el change tracker un
    // RemoveItem no las ve borradas. Lo mismo vale para Parties: sin la fila vieja trackeada,
    // volver a prender el switch ("usa los datos del cliente") no borraria nada. Mismo criterio que ProductRepository.FindAsync con
    // PriceScales.
    //
    // AsSingleQuery explicito, no por defecto: Parties tiene como mucho 2 filas
    // (QuotationParties), asi que el cartesiano con Items solo las duplica. Split costaria 3
    // round-trips y, con tracking, una lectura no consistente entre queries. Declararlo ademas
    // calla el warning 20504 de EF (MultipleCollectionIncludeWarning).
    public Task<Quotation?> FindAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Live
            .Include(quotation => quotation.Items)
            .Include(quotation => quotation.Parties)
            .AsSingleQuery()
            .SingleOrDefaultAsync(
                quotation => quotation.TenantId == tenantId && quotation.Id == quotationId,
                cancellationToken);

    // SELECT 1 y no FromSql: sólo se quiere el candado, sin mapear la fila. Sin transacción se soltaría al terminar la
    // sentencia y no protegería nada.
    public Task LockAsync(Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The quotation row lock needs an open transaction.");
        }

        return dbContext.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM quotations.quotations WHERE id = {quotationId.Value} AND tenant_id = {tenantId} FOR UPDATE",
            cancellationToken);
    }

    // Con tracking: el consumidor de Soporte cambia el estimador de la cotización que encuentra. Sin Include: el plan no
    // usa líneas ni partes.
    public Task<Quotation?> FindByEstimationTaskAsync(
        Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
        Live.SingleOrDefaultAsync(
            quotation => quotation.TenantId == tenantId && quotation.ProjectEstimationTaskId == taskId,
            cancellationToken);

    // Mismos Include que FindAsync —el cálculo previo pinta las líneas y recalcula con ellas—, sin
    // tracking a propósito (spec 2026-09-17, decisión 4). AsSingleQuery por el mismo motivo que
    // en FindAsync.
    public Task<Quotation?> FindUntrackedAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Live
            .AsNoTracking()
            .Include(quotation => quotation.Items)
            .Include(quotation => quotation.Parties)
            .AsSingleQuery()
            .SingleOrDefaultAsync(
                quotation => quotation.TenantId == tenantId && quotation.Id == quotationId,
                cancellationToken);

    public Task<QuotationHeader?> FindHeaderAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && quotation.Id == quotationId)
            .Select(quotation => new QuotationHeader(quotation.Kind, quotation.ClientId))
            .SingleOrDefaultAsync(cancellationToken);

    private const string LikeEscapeCharacter = "\\";

    // Mismo criterio que CustomerRepository.EscapeLikeWildcards/LikePattern: un numero de
    // cotizacion buscado que por casualidad trae "%" o "_" no debe actuar como comodin SQL.
    private static string EscapeLikeWildcards(string term) => term
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    private static string? LikePattern(string? term)
    {
        var trimmed = term?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : $"%{EscapeLikeWildcards(trimmed)}%";
    }

    public async Task<(IReadOnlyList<Quotation> Items, int Total)> SearchAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = FilteredQuery(
            tenantId, clientId, clientIds, advisorId, status, createdFrom, createdBefore, quotationNumber);

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(quotation => quotation.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    // Spec 814: el tope por miembro. IX_quotations_tenant_created_at_number acota la consulta a lo creado por la empresa en la ventana.
    public async Task<IReadOnlyList<DateTimeOffset>> ListProjectPlanCreationsSinceAsync(
        Guid tenantId, MemberId createdBy, DateTimeOffset since, CancellationToken cancellationToken) =>
        await Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId
                && quotation.CreatedAt > since
                && quotation.CreatedBy == createdBy
                && quotation.ProjectStage != null)
            .OrderByDescending(quotation => quotation.CreatedAt)
            .Select(quotation => quotation.CreatedAt)
            .ToListAsync(cancellationToken);

    // Spec 2026-12-15 §2: la lista de cotizaciones con plan. El discriminador es el espejo project_stage; la búsqueda, ILIKE escapado
    // sobre el número y el nombre del proyecto (el mismo LikePattern de arriba, para que un % o un _ buscado no sea comodín); el líder
    // es el asesor. Sin Include: la fila no pinta líneas ni partes, y el alcance viaja en el jsonb. Cada orden es total (spec 777),
    // para que dos páginas seguidas no repitan ni salten filas.
    public async Task<(IReadOnlyList<Quotation> Items, int Total)> SearchProjectPlansAsync(
        Guid tenantId,
        string? search,
        IReadOnlyCollection<Guid>? searchClientIds,
        ProjectQuotationStage? stage,
        QuotationStatus? status,
        MemberId? leadId,
        ProjectQuotationSort sort,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && quotation.ProjectStage != null);

        var pattern = LikePattern(search);
        if (pattern is not null)
        {
            // El nombre del cliente lo resolvió el handler a ids por el puerto de Customers: aquí no se lee su tabla.
            var clientIds = searchClientIds ?? [];
            query = query.Where(quotation =>
                EF.Functions.ILike(quotation.QuotationNumber, pattern, LikeEscapeCharacter)
                || EF.Functions.ILike(quotation.ProjectName!, pattern, LikeEscapeCharacter)
                || clientIds.Contains(quotation.ClientId));
        }

        if (stage is { } projectStage)
        {
            query = query.Where(quotation => quotation.ProjectStage == projectStage);
        }

        if (status is { } quotationStatus)
        {
            query = query.Where(quotation => quotation.Status == quotationStatus);
        }

        if (leadId is { } lead)
        {
            query = query.Where(quotation => quotation.AdvisorId == lead);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await Ordered(query, sort)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    // Sin fecha al final y, entre empatadas, por id. La fecha prometida es la columna que calcula la base desde el jsonb; en
    // Created desempata el número, que es único por tenant y lo sirve el índice (tenant, created_at, number).
    private static IOrderedQueryable<Quotation> Ordered(IQueryable<Quotation> query, ProjectQuotationSort sort) =>
        sort switch
        {
            ProjectQuotationSort.Promised => query
                .OrderBy(quotation =>
                    EF.Property<string?>(quotation, QuotationsDbContext.QuotationProjectPromisedOn) == null)
                .ThenBy(quotation => EF.Property<string?>(quotation, QuotationsDbContext.QuotationProjectPromisedOn))
                .ThenBy(quotation => quotation.Id),
            ProjectQuotationSort.ValidUntil => query
                .OrderBy(quotation => quotation.ValidUntil == null)
                .ThenBy(quotation => quotation.ValidUntil)
                .ThenBy(quotation => quotation.Id),
            _ => query
                .OrderByDescending(quotation => quotation.CreatedAt)
                .ThenByDescending(quotation => quotation.QuotationNumber),
        };

    // Spec 2026-12-15 §2 (D-17): cuántas cotizaciones con plan, no anuladas, usan cada rol. Es SQL sobre la propia tabla del módulo: las
    // estimaciones viven en el jsonb project_plan (forma camelCase que serializa el DbContext, sin tabla propia, a propósito), así que
    // el conteo recorre las de las fases (scope.phases[*].items[*].estimates[*]) y las de los ítems sueltos (scope.items[*].estimates[*]).
    // count(DISTINCT quotation_id): un rol en varios ítems de la misma cotización suma una. El tenant se filtra en las dos ramas; la
    // prueba que ata los nombres de la ruta del jsonb es ProjectRoleQuotationCountApiTests. Si cambia la forma del plan, esta consulta
    // devuelve cero sin fallar: renombrar un campo del plan es tocar también estas dos rutas.
    public async Task<IReadOnlyDictionary<Guid, int>> CountProjectPlansByRoleAsync(
        Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<RoleCountRow>($"""
            SELECT used.role_id AS "RoleId", count(DISTINCT used.quotation_id)::int AS "Count"
            FROM (
                SELECT q.id AS quotation_id, (estimate.value ->> 'roleId')::uuid AS role_id
                FROM quotations.quotations q,
                    jsonb_path_query(q.project_plan, '$.scope.phases[*].items[*].estimates[*]') AS estimate(value)
                WHERE q.tenant_id = {tenantId} AND q.project_stage IS NOT NULL AND q.status <> 'Voided'
                UNION ALL
                SELECT q.id AS quotation_id, (estimate.value ->> 'roleId')::uuid AS role_id
                FROM quotations.quotations q,
                    jsonb_path_query(q.project_plan, '$.scope.items[*].estimates[*]') AS estimate(value)
                WHERE q.tenant_id = {tenantId} AND q.project_stage IS NOT NULL AND q.status <> 'Voided'
            ) used
            GROUP BY used.role_id
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.RoleId, row => row.Count);
    }

    // Los ids van en orden en una consulta y las entidades en otra (tarjeta 812): un jsonb ilegible deja fuera sólo a su cotización, registrada,
    // en vez de tumbar la lista de proyectos de la empresa. Las dos consultas filtran por tenant.
    public async Task<IReadOnlyList<Quotation>> ListApprovedProjectPlansAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var approved = Live
            .AsNoTracking()
            .Where(quotation =>
                quotation.TenantId == tenantId
                && quotation.ProjectStage != null
                && quotation.Status == QuotationStatus.Approved);
        var ids = await approved
            .OrderByDescending(quotation => quotation.CreatedAt)
            .ThenByDescending(quotation => quotation.QuotationNumber)
            .Select(quotation => quotation.Id)
            .ToArrayAsync(cancellationToken);
        var rows = await ReadableRows.ReadAsync(
            ids,
            (batch, token) => approved.Where(quotation => batch.Contains(quotation.Id)).ToListAsync(token),
            (id, exceptionType) => LogUnreadableApprovedPlan(logger, id.Value, exceptionType),
            cancellationToken);
        var read = rows.ToDictionary(quotation => quotation.Id);
        return ids.Where(read.ContainsKey).Select(id => read[id]).ToList();
    }

    // Sin el nombre, el contenido ni el mensaje de la excepción, que puede traer el dato.
    [LoggerMessage(Level = LogLevel.Error, Message = "The approved quotation {QuotationId} cannot be read ({ExceptionType}); it is left out.")]
    private static partial void LogUnreadableApprovedPlan(ILogger logger, Guid quotationId, string exceptionType);

    private sealed class RoleCountRow
    {
        public Guid RoleId { get; init; }

        public int Count { get; init; }
    }

    // Keyset sobre (CreatedAt, QuotationNumber), los dos descendentes: el orden de la tabla con el
    // número —único por tenant— como desempate. El lote siguiente es "lo que viene después de la
    // última fila leída" y no un offset, así que una cotización creada o que sale del filtro
    // durante el export no repite ni salta filas (spec 2026-09-12, D8). El corte es una comparación
    // de filas de Postgres, `(created_at, quotation_number) < (@fecha, @numero)`, que Npgsql traduce
    // desde EF.Functions.LessThan: IX_quotations_tenant_created_at_number la resuelve como un rango,
    // y el número se compara con la collation de la columna, la misma del ORDER BY de abajo.
    public async Task<IReadOnlyList<Quotation>> ListForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        QuotationExportCursor? after,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = FilteredQuery(
            tenantId, clientId, clientIds, advisorId, status, createdFrom, createdBefore, quotationNumber);

        if (after is not null)
        {
            var createdAt = after.CreatedAt;
            var number = after.QuotationNumber;
            query = query.Where(quotation => EF.Functions.LessThan(
                ValueTuple.Create(quotation.CreatedAt, quotation.QuotationNumber),
                ValueTuple.Create(createdAt, number)));
        }

        return await query
            .OrderByDescending(quotation => quotation.CreatedAt)
            .ThenByDescending(quotation => quotation.QuotationNumber)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    // Un EXISTS sobre el mismo FilteredQuery: el pedido de exportación pregunta si hay algo sin
    // traerse ninguna fila.
    public Task<bool> AnyForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        CancellationToken cancellationToken) =>
        FilteredQuery(
                tenantId, clientId, clientIds, advisorId, status, createdFrom, createdBefore, quotationNumber)
            .AnyAsync(cancellationToken);

    // Los filtros del listado y de su Excel salen de aca y de ningun otro lado: si cada camino
    // armara los suyos, tarde o temprano el archivo diria algo distinto de la pantalla.
    //
    // AsNoTracking y sin Include(Items) a propósito: el listado (US-8) sólo pinta encabezado --
    // número, cliente, asesora, fecha, total, estado -- nunca líneas de producto, así que
    // traerlas acá sería el mismo N+1 innecesario que ProductRepository.SearchAsync evita no
    // trayendo lo que la fila no muestra.
    private IQueryable<Quotation> FilteredQuery(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber)
    {
        // Spec 2026-12-15 §2: una cotización con plan no está en la lista, ni en el histórico del cliente, ni en el Excel: los tres
        // salen de este filtro. Las ve la lista de Proyectos. Y sólo salen las estándar (spec 2026-12-24, 756): una fila
        // histórica del modelo de noviembre tampoco se lista.
        var query = Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && quotation.ProjectStage == null
                && quotation.Kind == QuotationKind.Standard);

        if (clientId is { } client)
        {
            query = query.Where(quotation => quotation.ClientId == client);
        }

        // `null` = sin filtro por NIT; una coleccion (incluso vacia, cuando el NIT buscado no
        // resolvio a ningun cliente) filtra por esos ids exactos.
        if (clientIds is not null)
        {
            query = query.Where(quotation => clientIds.Contains(quotation.ClientId));
        }

        var quotationNumberPattern = LikePattern(quotationNumber);
        if (quotationNumberPattern is not null)
        {
            query = query.Where(quotation =>
                EF.Functions.ILike(quotation.QuotationNumber, quotationNumberPattern, LikeEscapeCharacter));
        }

        if (advisorId is { } advisor)
        {
            query = query.Where(quotation => quotation.AdvisorId == advisor);
        }

        if (status is { } quotationStatus)
        {
            query = query.Where(quotation => quotation.Status == quotationStatus);
        }

        if (createdFrom is { } from)
        {
            query = query.Where(quotation => quotation.CreatedAt >= from);
        }

        if (createdBefore is { } before)
        {
            // Exclusivo: quien llama ya lo corrió al 00:00 local del día siguiente al "hasta" (spec
            // 2026-09-17, punto 3), así "hasta el 30" incluye todo el 30 del tenant.
            query = query.Where(quotation => quotation.CreatedAt < before);
        }

        return query;
    }

    // Devuelve ids y no lineas: la pregunta es "tiene al menos una", y traer las lineas para
    // contarlas seria cargar toda la pagina de items para descartarlos. `Items.Any()` se traduce
    // a un EXISTS por fila dentro de la misma consulta, filtrado por tenant como todo lo demas.
    public async Task<IReadOnlySet<Guid>> FindIdsWithItemsAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken)
    {
        if (quotationIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = quotationIds.ToArray();
        var found = await Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId
                && ids.Contains(quotation.Id)
                && quotation.Items.Any())
            .Select(quotation => quotation.Id)
            .ToListAsync(cancellationToken);

        return found.Select(id => id.Value).ToHashSet();
    }

    // La regla de Quotation.RequiresShipping en SQL (spec 2026-11-18 §5): dos EXISTS por fila en la misma consulta. Un
    // proyecto nunca se despacha (spec 2026-11-26 §6.4).
    public async Task<IReadOnlySet<Guid>> FindIdsRequiringShippingAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken)
    {
        if (quotationIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = quotationIds.ToArray();
        var found = await Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId
                && ids.Contains(quotation.Id)
                && quotation.Kind != QuotationKind.Project
                && (!quotation.Items.Any() || quotation.Items.Any(item => item.Kind == ProductKind.Physical)))
            .Select(quotation => quotation.Id)
            .ToListAsync(cancellationToken);

        return found.Select(id => id.Value).ToHashSet();
    }

    public async Task<IReadOnlyDictionary<QuotationId, string>> FindNumbersAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken)
    {
        if (quotationIds.Count == 0)
        {
            return new Dictionary<QuotationId, string>();
        }

        var ids = quotationIds.ToArray();
        var rows = await Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && ids.Contains(quotation.Id))
            .Select(quotation => new { quotation.Id, quotation.QuotationNumber })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id, row => row.QuotationNumber);
    }

    public async Task<IReadOnlyList<QuotationId>> ListDraftIdsFollowingCustomerAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken) =>
        await Live
            .AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId
                && quotation.ClientId == clientId
                && quotation.Status == QuotationStatus.Draft
                && quotation.SentAt == null
                && quotation.Kind == QuotationKind.Standard
                && quotation.ProjectStage == null)
            .OrderBy(quotation => quotation.CreatedAt)
            .Select(quotation => quotation.Id)
            .ToListAsync(cancellationToken);

    // Sin Include: el que la encuentra sólo lee su id, su número y su asesora (ExternalQuotationService).
    public Task<Quotation?> FindByExternalKeyAsync(
        Guid tenantId, string externalKey, CancellationToken cancellationToken) =>
        dbContext.Quotations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                quotation => quotation.TenantId == tenantId && quotation.ExternalKey == externalKey,
                cancellationToken);

    public void Add(Quotation quotation) => dbContext.Quotations.Add(quotation);

    public void AddHistoryEntry(QuotationHistoryEntry entry) =>
        dbContext.QuotationHistoryEntries.Add(entry);

    // Con tracking, a diferencia de ListHistoryAsync: quien lo pide lo hace para decidir si
    // regenerarlo, y en ese caso llama a Regenerate() sobre esta misma instancia.
    //
    // El tenant se filtra por columna propia y no por join con la cotizacion --como si hace el
    // historial-- porque quotation_pdfs si lleva tenant_id: la copia publica se arma con el, asi
    // que tenerlo a mano evita cargar la cotizacion entera solo para leerlo.
    public Task<QuotationPdf?> FindPdfAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        dbContext.QuotationPdfs
            .FirstOrDefaultAsync(
                pdf => pdf.QuotationId == quotationId && pdf.TenantId == tenantId,
                cancellationToken);

    public void AddPdf(QuotationPdf pdf) => dbContext.QuotationPdfs.Add(pdf);

    // El filtro de tenant va por la cotizacion y no por la entrada: quotation_history no lleva
    // tenant_id propio -- es hija de una cotizacion que si lo lleva. Sin este join, un id de otro
    // tenant devolveria su historial.
    public async Task<IReadOnlyList<QuotationHistoryEntry>> ListHistoryAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        await dbContext.QuotationHistoryEntries
            .AsNoTracking()
            .Where(entry => entry.QuotationId == quotationId
                && Live.Any(quotation =>
                    quotation.Id == quotationId && quotation.TenantId == tenantId))
            .OrderByDescending(entry => entry.EventAt)
            .ThenByDescending(entry => entry.CreatedAt)
            .ToListAsync(cancellationToken);
}
