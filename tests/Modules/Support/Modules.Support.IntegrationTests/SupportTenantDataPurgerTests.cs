using System.Globalization;
using System.Net;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Support.Application;
using Modules.Support.Domain;
using Modules.Support.Infrastructure;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Support.IntegrationTests.SupportApiHarness;
using static Modules.Support.IntegrationTests.SupportMessagingSeed;
using static Modules.Support.IntegrationTests.SupportPublicHarness;
using static Modules.Support.IntegrationTests.SupportTicketSeed;

namespace Modules.Support.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.7 (mensajería, tarea 6; DA-1 aprobada por el owner el 2026-12-09): el purgador de Soporte deja sin filas
/// lo de la empresa que se elimina, también las pruebas legales, y saca del bucket privado el PDF de cada respuesta formal antes de
/// borrar las filas. Cada empresa se siembra por las entradas del módulo: el formulario público publicado (con su empresa de
/// Companies), un radicado, tickets abiertos desde conversaciones que el seguimiento del hilo vincula o deja sin clasificar, el aviso de
/// «sin asignar», una nota con archivo, un adjunto, una respuesta formal con su PDF y la encuesta de resolver. Los consentimientos y los
/// textos legales de la fase 3 no tienen escritor desde el 2026-11-15 (<see cref="SupportConsent"/>), así que van por SQL.
/// </summary>
public sealed class SupportTenantDataPurgerTests(SupportTenantDeletionHost host) : IClassFixture<SupportTenantDeletionHost>
{
    private static readonly DateTimeOffset Since = ClockedSupportHost.Reception;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoSupportRowOfTheTenantAndKeepsTheOtherOne()
    {
        var factory = await host.StartTestAsync();
        var connectionString = ConnectionStringOf(factory);
        var tenant = await SeedAsync(factory);
        var witness = await SeedAsync(factory);
        using var scope = factory.Services.CreateScope();
        var purger = Purger(scope);
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.Id);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.Id);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));

        var purged = await purger.PurgeAsync(tenant.Id, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.Id), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.Id));
        Assert.Equal(0, await purger.PurgeAsync(tenant.Id, Ct));
    }

    [Fact]
    public async Task TheFormalReplyPdfLeavesTheBucket()
    {
        var factory = await host.StartTestAsync();
        var tenant = await SeedAsync(factory);
        var witness = await SeedAsync(factory);
        using var scope = factory.Services.CreateScope();

        await Purger(scope).PurgeAsync(tenant.Id, Ct);

        Assert.Contains(tenant.DocumentKey, host.Documents.Purged);
        Assert.False(host.Documents.Objects.ContainsKey(tenant.DocumentKey));
        Assert.True(host.Documents.Objects.ContainsKey(witness.DocumentKey));
    }

    [Fact]
    public async Task AnR2FailureKeepsTheRows()
    {
        var factory = await host.StartTestAsync();
        var tenant = await SeedAsync(factory);
        using var scope = factory.Services.CreateScope();
        var purger = Purger(scope);
        var before = await TenantDataPurgerRows.OfAsync(ConnectionStringOf(factory), purger, tenant.Id);

        host.Documents.FailPurge = true;
        try
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => purger.PurgeAsync(tenant.Id, Ct));
        }
        finally
        {
            host.Documents.FailPurge = false;
        }

        Assert.Equal(before, await TenantDataPurgerRows.OfAsync(ConnectionStringOf(factory), purger, tenant.Id));
        Assert.True(host.Documents.Objects.ContainsKey(tenant.DocumentKey));
    }

    // Spec §2.4: support.form_versions.organization_company_id apunta a companies.companies con una FK RESTRICT que no está en el
    // snapshot. Soporte corre en Default y Companies en AfterReferrers: el procesador real de la eliminación borra en ese orden y el motor
    // no rechaza nada (23001).
    [Fact]
    public async Task TheSupportPurgerRunsBeforeTheCompaniesOne()
    {
        var factory = await host.StartTestAsync();
        var tenant = await SeedAsync(factory);
        Assert.Equal(1L, await ScalarAsync(
            factory,
            "SELECT count(*) FROM support.form_versions WHERE tenant_id = @tenant AND organization_company_id IS NOT NULL",
            ("tenant", tenant.Id)));
        await using var scope = factory.Services.CreateAsyncScope();
        var deletion = TenantDeletion.Request(
            new Modules.Tenancy.Domain.TenantId(tenant.Id), tenant.Slug, "Support API Tests", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(deletion);
        await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);

        await scope.ServiceProvider.GetRequiredService<TenantDeletionProcessor>().ProcessAsync(deletion, Ct);

        Assert.Equal(TenantDeletionStatus.Completed, deletion.Status);
        Assert.Equal(0L, await ScalarAsync(factory, "SELECT count(*) FROM support.form_versions WHERE tenant_id = @tenant", ("tenant", tenant.Id)));
        Assert.Equal(0L, await ScalarAsync(factory, "SELECT count(*) FROM companies.companies WHERE tenant_id = @tenant", ("tenant", tenant.Id)));
    }

    private static ITenantDataPurger Purger(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "support");

    private static string ConnectionStringOf(QepApiFactory factory) =>
        factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

    private async Task<SeededTenant> SeedAsync(QepApiFactory factory)
    {
        var tenant = NewTenantId();
        var tenantId = Guid.Parse(tenant);
        // Tipos, ajustes, los tres documentos legales y el formulario publicado con su empresa de Companies.
        var slug = await SeedPublishedTenantAsync(factory, tenant);

        // El radicado: ticket, acceso con PIN, historial y aceptaciones legales.
        using (var visitor = VisitorClient(factory, NextIp()))
        {
            var filed = await PostJsonAsync(
                visitor,
                PublicUrl(slug, "/tickets"),
                NamedBody(await FirstTypeIdAsync(factory, tenant), await AnyCityIdAsync(factory), $"ana-{Guid.CreateVersion7():N}@example.com"));
            Assert.True(filed.StatusCode == HttpStatusCode.Created, await BodyAsync(filed));
        }

        var ticketId = new SupportTicketId(Guid.Parse((await TextAsync(
            factory, "SELECT id::text FROM support.tickets WHERE tenant_id = @tenant", ("tenant", tenantId)))!));
        var documentKey = await SeedTicketDetailsAsync(factory, tenantId, ticketId);
        await UpdateTicketAsync(
            factory, tenantId, ticketId, ticket => ticket.ChangeStatus(SupportTicketStatus.Resolved, Guid.CreateVersion7(), Since, Clock));

        await SeedThreadAsync(factory, tenantId);
        await SeedUnassignedAlertAsync(factory, tenant);
        await SeedLegacyConsentAsync(factory, tenantId, ticketId.Value);
        return new SeededTenant(tenantId, slug, documentKey);
    }

    /// <summary>Un adjunto, una nota con archivo y una respuesta formal enviada con su PDF en el bucket de prueba. Los archivos son
    /// referencias blandas a Storage, como las deja el formulario. Devuelve la clave del PDF.</summary>
    private async Task<string> SeedTicketDetailsAsync(QepApiFactory factory, Guid tenantId, SupportTicketId ticketId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ISupportTicketAttachmentRepository>().Add(SupportTicketAttachment.Attach(
            Guid.CreateVersion7(), tenantId, ticketId, Guid.CreateVersion7(), "factura.pdf", "application/pdf", 1024, Since));
        services.GetRequiredService<ISupportTicketNoteRepository>().Add(SupportTicketNote.Create(
            Guid.CreateVersion7(), tenantId, ticketId, Guid.CreateVersion7(), "Revisado con bodega.",
            [new SupportNoteFileSnapshot(Guid.CreateVersion7(), "guia.jpg", "image/jpeg", 2048)], Since));

        var reply = SupportTicketReply.Start(
            tenantId, ticketId, Guid.CreateVersion7(), SupportReplyChannel.Email, SupportReplyDelivery.Email, "Te enviamos la respuesta.",
            null, Guid.CreateVersion7(), Since);
        reply.MarkSent(null, Since.AddHours(1));
        var replies = services.GetRequiredService<ISupportReplyRepository>();
        replies.Add(reply);
        byte[] content = [0x25, 0x50, 0x44, 0x46];
        var key = await host.Documents.SaveAsync(tenantId, content, Ct);
        var number = (await TextAsync(factory, "SELECT number::text FROM support.tickets WHERE id = @id", ("id", ticketId.Value)))!;
        replies.AddDocument(SupportReplyDocument.Create(
            reply, "Decisión", null, Guid.CreateVersion7(), "Beto Asesor", "Coordinador", [], key,
            SupportReplyDocument.FileNameFor(SupportTicketNumber.Format(long.Parse(number, CultureInfo.InvariantCulture))),
            content, DateOnly.FromDateTime(Since.UtcDateTime), Since));
        await services.GetRequiredService<ISupportUnitOfWork>().SaveChangesAsync(Ct);
        return key;
    }

    /// <summary>Dos conversaciones: una con un ticket que la sigue (el entrante queda vinculado) y otra con dos (queda sin clasificar).
    /// El seguimiento del hilo corre a mano: el worker está apagado en este host.</summary>
    private static async Task SeedThreadAsync(QepApiFactory factory, Guid tenantId)
    {
        var followed = await SeedConversationAsync(factory, tenantId);
        await SaveConversationTicketAsync(factory, tenantId, followed, Since);
        await SeedMessageAsync(factory, tenantId, followed, Since.AddMinutes(5));
        var ambiguous = await SeedConversationAsync(factory, tenantId);
        await SaveConversationTicketAsync(factory, tenantId, ambiguous, Since);
        await SaveConversationTicketAsync(factory, tenantId, ambiguous, Since.AddMinutes(1));
        await SeedMessageAsync(factory, tenantId, ambiguous, Since.AddMinutes(5));

        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SupportThreadFollower>().ProcessBatchAsync(Ct);
    }

    /// <summary>El aviso de «sin asignar» prendido desde una semana antes, con un gerente como destinatario, y una pasada del worker
    /// cinco horas después: los tickets de conversación nacen sin asignar.</summary>
    private static async Task SeedUnassignedAlertAsync(QepApiFactory factory, string tenant)
    {
        var tenantId = Guid.Parse(tenant);
        var recipient = await SeedMemberAsync(factory, $"ana-{Guid.NewGuid():N}@example.com", "Ana", "admin", tenantId: tenant);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = await scope.ServiceProvider.GetRequiredService<ISupportSettingsRepository>().GetAsync(tenantId, Ct);
            settings.Update(
                settings.DueSoonBusinessDays,
                settings.FormalNextStep,
                settings.SurveyEnabled,
                settings.AutoCloseBusinessDays,
                new SupportUnassignedAlertSettings(true, 4, null, [recipient]),
                settings.TaskNoticeConnectionId,
                Since.AddDays(-7));
            await scope.ServiceProvider.GetRequiredService<ISupportUnitOfWork>().SaveChangesAsync(Ct);
        }

        await ActivatorUtilities.CreateInstance<SupportUnassignedAlertWorker>(factory.Services).RunOnceAsync(Since.AddHours(5), Ct);
    }

    private static async Task SeedLegacyConsentAsync(QepApiFactory factory, Guid tenantId, Guid ticketId)
    {
        var textVersion = Guid.CreateVersion7();
        await ExecuteAsync(
            factory,
            """
            INSERT INTO support.legal_text_versions
                (id, tenant_id, version, authorization_text, policy_text, policy_url, terms_text, created_at, created_by)
            VALUES (@id, @tenant, 1, 'Autorizo el tratamiento de mis datos.', NULL, 'https://lulo.example.com/privacidad', NULL, @at, @author)
            """,
            ("id", textVersion), ("tenant", tenantId), ("at", Since), ("author", Guid.CreateVersion7()));
        await ExecuteAsync(
            factory,
            """
            INSERT INTO support.consents
                (id, tenant_id, ticket_id, legal_text_version_id, legal_text_version, accepted_at, authorization_text, policy_text,
                 policy_url, terms_text, visitor_ip)
            VALUES (@id, @tenant, @ticket, @text, 1, @at, 'Autorizo el tratamiento de mis datos.', NULL,
                 'https://lulo.example.com/privacidad', NULL, '198.18.0.1')
            """,
            ("id", Guid.CreateVersion7()), ("tenant", tenantId), ("ticket", ticketId), ("text", textVersion), ("at", Since));
    }

    private sealed record SeededTenant(Guid Id, string Slug, string DocumentKey);
}

/// <summary>
/// <see cref="SupportPublicHost"/> sin el worker de la eliminación de empresas: la prueba corre <see cref="TenantDeletionProcessor"/> a
/// mano con la eliminación que registra, y el worker la tomaría por detrás.
/// </summary>
public sealed class SupportTenantDeletionHost : SupportPublicHost
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        var workers = services
            .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType?.Name == "TenantDeletionWorker")
            .ToList();
        Assert.Single(workers);
        foreach (var descriptor in workers)
        {
            services.Remove(descriptor);
        }
    }
}
