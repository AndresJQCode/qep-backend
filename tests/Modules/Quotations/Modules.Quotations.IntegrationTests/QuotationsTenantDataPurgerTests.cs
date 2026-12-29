using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3, §2.6 y §2.7: el purgador de Quotations deja sin filas lo de la empresa que se elimina, borra de R2 la copia
/// pública de sus comprobantes de pago y sus PDF de cotización guardados, y no toca nada de la otra. Se siembra por las rutas del
/// módulo (con la opción de enlaces públicos prendida) y se mira la base y los dobles de los dos buckets.
/// </summary>
public sealed class QuotationsTenantDataPurgerTests
{
    private const string SettingsRead = "tenancy.settings.read";
    private const string SettingsUpdate = "tenancy.settings.update";

    private static readonly string[] Permissions = [.. ManagerPermissions, SettingsRead, SettingsUpdate];

    private static readonly string[] SeededTables =
    [
        "carrier_names", "carriers", "document_send_leases", "draft_catalog_refreshes", "export_jobs", "order_number_counters",
        "orders", "orders_export_layouts",
        "pdf_payment_account", "pdf_sections", "quotation_number_counters", "quotation_pdfs", "quotations",
        "tenant_minimum_totals", "tenant_quotation_settings",
    ];

    private static readonly string[] CarrierExternalNames = ["Coord"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoQuotationsRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), publicPaymentProofLinks: true);
        var tenant = await SeedAsync(factory);
        var witness = await SeedAsync(factory);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var witnessBefore = await TenantDataPurgerRows.OfAsync(database.GetConnectionString(), purger, witness, keyWithColumn: true);
        var before = await TenantDataPurgerRows.OfAsync(database.GetConnectionString(), purger, tenant, keyWithColumn: true);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in SeededTables)
        {
            Assert.True(before[$"{seeded}.tenant_id"] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(database.GetConnectionString(), purger, tenant, keyWithColumn: true), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(database.GetConnectionString(), purger, witness, keyWithColumn: true));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    // Spec 2026-12-15 §2: el hilo de una cotización con plan (comentarios y sus archivos) se va con la empresa. La tabla de comentarios
    // lleva tenant_id, así que el purgador la declara (TenantDeletionCoverageTests); el borrado de las cotizaciones la arrastra en
    // cascada, y sus archivos con ella.
    [Fact]
    public async Task ThePurgeAlsoRemovesTheCommentThreadOfAPlanQuotation()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var tenant = await SeedThreadAsync(factory, connectionString);
        var witness = await SeedThreadAsync(factory, connectionString);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        Assert.Contains(purger.Tables, table => table.Table == "project_quotation_comments" && table.Column == "tenant_id");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness, keyWithColumn: true);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant, keyWithColumn: true);
        Assert.Equal(1, before["project_quotation_comments.tenant_id"]);
        Assert.Equal(1L, await FilesOfAsync(connectionString, tenant));

        await purger.PurgeAsync(tenant, Ct);

        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant, keyWithColumn: true), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness, keyWithColumn: true));
        // Los archivos del comentario de la empresa borrada se fueron con él; el de la otra sigue.
        Assert.Equal(0L, await FilesOfAsync(connectionString, tenant));
        Assert.Equal(1L, await FilesOfAsync(connectionString, witness));
    }

    private static async Task<long> FilesOfAsync(string connectionString, Guid? tenantId = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM quotations.project_quotation_comment_files f
            JOIN quotations.project_quotation_comments c ON c.id = f.comment_id
            WHERE @tenant::uuid IS NULL OR c.tenant_id = @tenant::uuid
            """,
            connection);
        command.Parameters.AddWithValue("tenant", (object?)tenantId ?? DBNull.Value);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    // Un tenant con una cotización con plan y un comentario con un archivo (la fila del archivo por SQL: es una referencia blanda a
    // Storage y lo que importa acá es que se vaya con el comentario).
    private static async Task<Guid> SeedThreadAsync(QepApiFactory factory, string connectionString)
    {
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        using var _ = manager;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var quotation = await CreateAsync(
            manager,
            tenantId,
            new
            {
                clientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal.",
                leadMemberId = leadId,
                estimatorMemberId = leadId,
            });
        var commented = await manager.PostAsJsonAsync(
            $"{ProjectsUrl(tenantId)}/quotations/{quotation.Id}/comments",
            new { text = "Una nota.", fileIds = Array.Empty<Guid>() },
            Ct);
        commented.EnsureSuccessStatusCode();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO quotations.project_quotation_comment_files (comment_id, file_id, position, file_name, mime_type, size_bytes)
            SELECT id, @file, 0, 'acta.pdf', 'application/pdf', 2048
            FROM quotations.project_quotation_comments WHERE tenant_id = @tenant
            """,
            connection);
        command.Parameters.AddWithValue("file", Guid.CreateVersion7());
        command.Parameters.AddWithValue("tenant", tenantId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        return tenantId;
    }

    [Fact]
    public async Task ThePublicPaymentProofAndTheSavedPdfLeaveTheBuckets()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), publicPaymentProofLinks: true);
        var tenant = await SeedAsync(factory);
        var witness = await SeedAsync(factory);
        var proofKeys = await KeysAsync(database.GetConnectionString(), "p.public_storage_key", "quotations.order_payment_proofs p JOIN quotations.orders o ON o.id = p.order_id", "o.tenant_id", tenant);
        var pdfKeys = await KeysAsync(database.GetConnectionString(), "storage_key", "quotations.quotation_pdfs", "tenant_id", tenant);
        var witnessProofKeys = await KeysAsync(database.GetConnectionString(), "p.public_storage_key", "quotations.order_payment_proofs p JOIN quotations.orders o ON o.id = p.order_id", "o.tenant_id", witness);
        var proofKey = Assert.Single(proofKeys);
        var pdfKey = Assert.Single(pdfKeys);
        Assert.Contains(proofKey, factory.PublicObjectStorage.Copies.Keys);
        using var scope = factory.Services.CreateScope();

        await PurgerOf(scope).PurgeAsync(tenant, Ct);

        Assert.DoesNotContain(proofKey, factory.PublicObjectStorage.Copies.Keys);
        Assert.Contains(proofKey, factory.PublicObjectStorage.DeletedKeys);
        Assert.Equal([pdfKey], factory.PdfStorage.DeletedKeys);
        // La copia de la otra empresa sigue en el bucket.
        Assert.Equal(witnessProofKeys.Order(StringComparer.Ordinal), factory.PublicObjectStorage.Copies.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnR2FailureKeepsTheRows()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), publicPaymentProofLinks: true);
        var tenant = await SeedAsync(factory);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var before = await TenantDataPurgerRows.OfAsync(database.GetConnectionString(), purger, tenant, keyWithColumn: true);
        factory.PdfStorage.FailDeletes = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => purger.PurgeAsync(tenant, Ct));

        Assert.Equal(before, await TenantDataPurgerRows.OfAsync(database.GetConnectionString(), purger, tenant, keyWithColumn: true));

        // El reintento, con R2 de vuelta, borra todo.
        factory.PdfStorage.FailDeletes = false;
        await purger.PurgeAsync(tenant, Ct);
        Assert.All(await TenantDataPurgerRows.OfAsync(database.GetConnectionString(), purger, tenant, keyWithColumn: true), row => Assert.Equal(0, row.Value));
    }

    [Fact]
    public async Task TheCountIsOrdersQuotationsAndProofs()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), publicPaymentProofLinks: true);
        var tenant = await SeedAsync(factory);
        await SeedAsync(factory);
        using var scope = factory.Services.CreateScope();

        var counts = await PurgerOf(scope).CountAsync(tenant, Ct);

        Assert.Equal(TenantDataCounts.Zero with { Orders = 1, Quotations = 1, Payments = 1 }, counts);
    }

    // Tarjeta 604: el conteo de la vista previa no incluye las eliminadas (nadie las ve), pero la purga sí las borra: la fila oculta
    // conserva datos de las partes y se va con la empresa.
    [Fact]
    public async Task TheCountLeavesOutDeletedQuotationsAndThePurgeRemovesThem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), publicPaymentProofLinks: true);
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        await CreateQuotationAsync(client, tenantId, customerId);
        var gone = await CreateQuotationAsync(client, tenantId, customerId);
        await ExecuteSqlAsync(factory, $"UPDATE quotations.quotations SET deleted_at = now() WHERE id = '{gone.Id}'");
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);

        Assert.Equal(1, (await purger.CountAsync(tenantId, Ct)).Quotations);
        await purger.PurgeAsync(tenantId, Ct);

        Assert.Equal(
            0,
            await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Quotations
                .CountAsync(quotation => quotation.TenantId == tenantId, Ct));
    }

    // Tarjeta 606: el conteo de la vista previa no incluye los pedidos eliminados (nadie los ve), pero la purga sí los borra.
    [Fact]
    public async Task TheCountLeavesOutDeletedOrdersAndThePurgeRemovesThem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), publicPaymentProofLinks: true);
        var tenantId = await SeedAsync(factory);
        await ExecuteSqlAsync(factory, $"UPDATE quotations.orders SET deleted_at = now() WHERE tenant_id = '{tenantId}'");
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);

        Assert.Equal(0, (await purger.CountAsync(tenantId, Ct)).Orders);
        await purger.PurgeAsync(tenantId, Ct);

        Assert.Equal(
            0,
            await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Orders
                .CountAsync(order => order.TenantId == tenantId, Ct));
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "quotations");

    /// <summary>Un tenant con una cotización enviada (su PDF guardado), el pedido que nació de ella con un comprobante de pago
    /// público, una transportadora, la plantilla de exportación, el contenido del PDF y un trabajo de exportación. Devuelve el
    /// id del tenant.</summary>
    private static async Task<Guid> SeedAsync(QepApiFactory factory)
    {
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, customerId, productId);
        var proofFileId = await CreateAvailablePaymentProofFileAsync(client, factory, tenantId);

        var converted = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/order",
            new ConvertQuotationToOrderRequest(null, [new OrderPaymentProofRequest(proofFileId, 10_000m)]),
            Ct);
        converted.EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/carriers",
            new { name = "Coordinadora", externalNames = CarrierExternalNames, supportsCashOnDelivery = true },
            Ct)).EnsureSuccessStatusCode();

        var section = new PdfSectionDto(true, true, true, "Entrega", "<p>Dos días.</p>");
        var disabled = new PdfSectionDto(false, true, true, string.Empty, string.Empty);
        (await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations/settings/pdf-content",
            new { paymentNotice = disabled, terms = disabled, deliveryProcess = section, paymentAccount = new PdfPaymentAccountDto(true, true, true) },
            Ct)).EnsureSuccessStatusCode();

        var layoutUrl = $"/api/v1/tenants/{tenantId}/orders-export-layout";
        var layout = JsonNode.Parse(await client.GetStringAsync(layoutUrl, Ct))!;
        layout["columns"]![0]!["header"] = "EMPRESA PROPIA";
        using var put = new HttpRequestMessage(HttpMethod.Put, layoutUrl)
        {
            Content = JsonContent.Create(new { columns = layout["columns"] }),
        };
        put.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        (await client.SendAsync(put, Ct)).EnsureSuccessStatusCode();

        await EnqueueExportJobAsync(factory, tenantId, ownerUserId);

        // Spec 2026-12-11 CA10: el lease de un envío deja su fila aunque se suelte.
        await using (var leaseScope = factory.Services.CreateAsyncScope())
        {
            var leases = leaseScope.ServiceProvider.GetRequiredService<IDocumentSendLeases>();
            var lease = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, quotation.Id, TimeSpan.FromMinutes(5), Ct);
            await leases.ReleaseAsync(tenantId, SendLeaseDocument.Quotation, quotation.Id, lease!.Value, Ct);
        }

        // Spec 903: una fila de la cola sin borrador, que la cascada de quotations no arrastra.
        // Vence mañana para que el worker del host no la tome antes de contarla.
        Assert.Equal(1, await ExecuteSqlAsync(
            factory,
            "INSERT INTO quotations.draft_catalog_refreshes (quotation_id, tenant_id, requested_at, next_attempt_at, attempts) " +
            $"VALUES ('{Guid.CreateVersion7()}', '{tenantId}', now(), now() + interval '1 day', 0)"));

        return tenantId;
    }

    private static async Task<List<string>> KeysAsync(string connectionString, string column, string from, string tenantColumn, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        // Los nombres salen de las llamadas de arriba, nunca de una entrada.
        await using var command = new NpgsqlCommand(
            $"SELECT {column} FROM {from} WHERE {tenantColumn} = @tenant AND {column} IS NOT NULL", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        var keys = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

}
