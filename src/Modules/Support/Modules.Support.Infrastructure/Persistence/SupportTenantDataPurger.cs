using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Support.Application;

namespace Modules.Support.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.7 (mensajería): todo lo que Soporte guarda de la empresa, también las pruebas legales (consentimientos,
/// aceptaciones, documentos y textos legales, respuestas formales) y el PDF de cada respuesta formal en el bucket privado: el owner
/// aprobó borrarlas con la empresa el 2026-12-09 (DA-1), y ésta es su única purga. R2 va primero y por lotes con avance por clave: un
/// fallo sube antes de borrar las filas, así que el reintento vuelve a borrar lo mismo. Los adjuntos y los archivos de las notas son
/// filas de <c>storage.file_resources</c> y los borra el purgador de Storage.
///
/// <para><c>support.form_versions.organization_company_id</c> apunta a <c>companies.companies</c> por FK RESTRICT (spec §2.4): este
/// purgador corre en <see cref="TenantDataPurgeStage.Default"/> y Companies en <see cref="TenantDataPurgeStage.AfterReferrers"/>.</para>
/// </summary>
internal sealed class SupportTenantDataPurger(SupportDbContext dbContext, ISupportDocumentStorage documentStorage) : ITenantDataPurger
{
    private const int KeyBatchSize = 200;

    public string Source => "support";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("support", "consents"),
        new("support", "form_versions"),
        new("support", "legal_acceptances"),
        new("support", "legal_document_versions"),
        new("support", "legal_text_versions"),
        new("support", "tenant_settings"),
        new("support", "ticket_access"),
        new("support", "ticket_attachments"),
        new("support", "ticket_events"),
        new("support", "ticket_messages"),
        new("support", "ticket_notes"),
        new("support", "ticket_replies"),
        new("support", "ticket_reply_documents"),
        new("support", "ticket_surveys"),
        new("support", "ticket_types"),
        new("support", "tickets"),
        new("support", "unassigned_alerts"),
        new("support", "unclassified_messages"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Soporte.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await DeleteFormalReplyDocumentsAsync(tenantId, cancellationToken);

        // RESTRICT hacia tickets: por eso va antes.
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.ticket_surveys WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a acceso, adjuntos, eventos, mensajes, notas (con ticket_note_files) y respuestas (con ticket_reply_documents).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.tickets WHERE tenant_id = {tenantId}", cancellationToken);

        // RESTRICT desde tickets: por eso va después.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.ticket_types WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.unassigned_alerts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.unclassified_messages WHERE tenant_id = {tenantId}", cancellationToken);

        // Las pruebas legales (DA-1): las aceptaciones antes que las versiones que aceptan.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.consents WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.legal_acceptances WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.legal_text_versions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.legal_document_versions WHERE tenant_id = {tenantId}", cancellationToken);

        // Su FK a companies.companies es RESTRICT (spec §2.4).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.form_versions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM support.tenant_settings WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }

    /// <summary>Borra del bucket privado el PDF de cada respuesta formal de la empresa.</summary>
    private async Task DeleteFormalReplyDocumentsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var last = string.Empty;
        while (true)
        {
            // Las filas siguen en pie hasta que todo R2 salió bien, así que se avanza por clave y no por posición.
            var keys = await dbContext.Database.SqlQuery<string>($"""
                SELECT storage_key AS "Value"
                FROM support.ticket_reply_documents
                WHERE tenant_id = {tenantId} AND storage_key > {last}
                ORDER BY storage_key
                LIMIT {KeyBatchSize}
                """).ToListAsync(cancellationToken);
            if (keys.Count == 0)
            {
                return;
            }

            foreach (var key in keys)
            {
                await documentStorage.PurgeAsync(key, cancellationToken);
            }

            last = keys[^1];
        }
    }
}
