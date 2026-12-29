using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Ai.Application;
using Modules.Ai.Domain;
using Modules.Customers.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Messaging;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Npgsql;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 901: los borradores siguen los datos tributarios de su cliente. El cliente se edita por la API (que deja
/// <c>customers.customer.tax-data-changed.v1</c> en el outbox) y el lote se vacía a mano con el procesador: el host de prueba no corre
/// workers.
///
/// Fixture: empresa colombiana en la primera ciudad sembrada con «ReteICA Bogotá» 0,966 %, un producto de 119.000 con IVA del 19 %
/// adentro (base 100.000) y sin descuentos por escala, y dos Retefuente (compras 2,5 % y servicios 4 %).
/// </summary>
public sealed class QuotationsCustomerEventsConsumerTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string ChangedEvent = "customers.customer.tax-data-changed.v1";
    private const string Consumer = "quotations.customer-events";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // CA-1 y CA-7.
    [Fact]
    public async Task MarkingTheSurplusUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        var created = await DraftAsync(fx, customer.Id);
        Assert.Equal((119_000m, false), (created.Total, created.CustomerVatSurplus));

        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((true, 0m, 100_000m, 100_000m), (saved.CustomerVatSurplus, saved.TaxAmount, saved.Total, saved.NetTotal));
        Assert.Equal(created.Version + 1, saved.Version);
        Assert.Equal(100_000m, await ListedTotalAsync(fx, customer.Id, created.Id));
        var entry = Assert.Single(await SystemEditsAsync(fx, created.Id));
        Assert.Contains("ahora tiene excedente de IVA", entry.Details, StringComparison.Ordinal);
        Assert.Single(await AuditActionsAsync(fx, created.Id), action => action == CustomerTaxDataApplier.AuditAction);
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // CA-2: la retención que el cliente dejó sale y la nueva entra.
    [Fact]
    public async Task ChangingTheWithholdingsUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx, withholdings: [fx.Retefuente]);
        var created = await DraftAsync(fx, customer.Id);
        Assert.Equal(2_500m, created.RetentionAmount);

        await ChangeCustomerAsync(fx, customer, vatSurplus: false, withholdings: [fx.Servicios]);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal(fx.Servicios, Assert.Single(saved.Withholdings).TaxRateId);
        Assert.Equal((4_000m, 119_000m, 115_000m), (saved.RetentionAmount, saved.Total, saved.NetTotal));
        var entry = Assert.Single(await SystemEditsAsync(fx, created.Id));
        Assert.Contains("se agregó Retefuente servicios 4 %", entry.Details, StringComparison.Ordinal);
        Assert.Contains("se quitó Retefuente 2,5 %", entry.Details, StringComparison.Ordinal);
    }

    // CA-2: volverse agente retenedor en el municipio agrega la ReteICA de la empresa. El SQL de la agencia no publica, así que el
    // evento se escribe a mano.
    [Fact]
    public async Task BecomingAnAgentAddsReteIca()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        var created = await DraftAsync(fx, customer.Id);
        Assert.Empty(created.Withholdings);

        await SetWithholdingAgentAsync(fx.Factory, fx.TenantId, customer.Id, fx.City.CityId);
        await PublishChangedAsync(fx, customer.Id);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        var row = Assert.Single(saved.Withholdings);
        Assert.Equal((fx.ReteIca, 966m), (row.TaxRateId, row.Amount));
        Assert.Equal(966m, saved.RetentionAmount);
    }

    // CA-3: con facturación propia los totales y lo que escribió el asesor no se mueven, y volver a los datos del cliente usa los vigentes.
    [Fact]
    public async Task OwnBillingKeepsWhatTheAdvisorTyped()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx, withholdings: [fx.Retefuente]);
        var draft = await DraftAsync(fx, customer.Id);
        var created = await ReadAsync(await PutAsync(fx, draft, Body(draft, OwnBilling(fx, [fx.Retefuente]))));

        await ChangeCustomerAsync(fx, customer, vatSurplus: true, withholdings: [fx.Servicios]);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal(
            (created.Total, created.TaxAmount, created.RetentionAmount, created.NetTotal),
            (saved.Total, saved.TaxAmount, saved.RetentionAmount, saved.NetTotal));
        Assert.Equal((false, (bool?)false), (saved.CustomerVatSurplus, saved.BillingVatSurplus));
        Assert.Equal([fx.Retefuente], saved.BillingWithholdingTaxRates.Select(rate => rate.Id));
        Assert.Equal([fx.Servicios], saved.CustomerWithholdingTaxRates.Select(rate => rate.Id));

        var back = await ReadAsync(await PutAsync(fx, saved, Body(saved)));
        Assert.Equal((true, 100_000m, 4_000m), (back.CustomerVatSurplus, back.Total, back.RetentionAmount));
    }

    // CA-4.
    [Fact]
    public async Task AnEditedMunicipalPercentageIsKept()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        await SetWithholdingAgentAsync(fx.Factory, fx.TenantId, customer.Id, fx.City.CityId);
        var draft = await DraftAsync(fx, customer.Id);
        var created = await ReadAsync(
            await PutAsync(fx, draft, Body(draft) with { WithholdingPercentages = [new("ReteICA", 0.8m)] }));
        Assert.Equal(800m, created.RetentionAmount);

        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        var row = Assert.Single(saved.Withholdings);
        Assert.Equal((0.8m, true, 800m), (row.Percentage, row.PercentageOverridden, row.Amount));
        Assert.Equal((100_000m, 99_200m), (saved.Total, saved.NetTotal));
    }

    // CA-5: sólo el borrador se mueve.
    [Fact]
    public async Task SentVoidedDeletedAndProjectQuotationsAndOrdersStayTheSame()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync(), ProjectManagerPermissions);
        await EnableModuleAsync(fx.Factory, fx.TenantId, TenantModuleKeys.Projects);
        var customer = await CustomerAsync(fx, withholdings: [fx.Retefuente]);

        var sent = await CreateSentQuotationAsync(fx.Client, fx.Factory, fx.TenantId, customer.Id, fx.ProductId);
        var expired = await CreateSentQuotationAsync(fx.Client, fx.Factory, fx.TenantId, customer.Id, fx.ProductId);
        Assert.Equal(1, await ExecuteSqlAsync(
            fx.Factory, $"UPDATE quotations.quotations SET status = 'Expired' WHERE id = '{expired.Id}'"));
        var converted = await CreateSentQuotationAsync(fx.Client, fx.Factory, fx.TenantId, customer.Id, fx.ProductId);
        using var conversion = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{converted.Id}/order", new ConvertQuotationToOrderRequest(null, []), Ct);
        Assert.True(conversion.StatusCode == HttpStatusCode.Created, await conversion.Content.ReadAsStringAsync(Ct));
        var voided = await DraftAsync(fx, customer.Id);
        using var voiding = await fx.Client.PostAsync($"{QuotationsUrl(fx.TenantId)}/{voided.Id}/void", content: null, Ct);
        Assert.Equal(HttpStatusCode.OK, voiding.StatusCode);
        var deleted = await DraftAsync(fx, customer.Id);
        using var deletion = await SendAsync(
            fx.Client, HttpMethod.Delete, $"{QuotationsUrl(fx.TenantId)}/{deleted.Id}",
            ifMatch: deleted.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        var project = await ProjectQuotationAsync(fx, customer.Id);
        var control = await DraftAsync(fx, customer.Id);

        Guid[] untouched = [sent.Id, expired.Id, converted.Id, voided.Id, deleted.Id, project];
        var before = await StoredAsync(fx.Factory, untouched);
        var orderBefore = await OrderAsync(fx, converted.Id);

        await ChangeCustomerAsync(fx, customer, vatSurplus: true, withholdings: [fx.Servicios]);
        await DrainAsync(fx.Factory);

        Assert.Equal(before, await StoredAsync(fx.Factory, untouched));
        Assert.Equal(orderBefore, await OrderAsync(fx, converted.Id));
        Assert.Equal(100_000m, (await GetAsync(fx, control.Id)).Total);
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // CA-6: ni el precio, ni el descuento, ni la tasa de IVA de la línea, aunque el catálogo ya tenga otro precio.
    [Fact]
    public async Task TheLinesStayTheSame()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        var created = await DraftAsync(fx, customer.Id, quantity: 3m);
        var lines = await LinesAsync(fx.Factory, created.Id);
        Assert.Equal(1, await ExecuteSqlAsync(
            fx.Factory,
            $"UPDATE catalog.product_prices SET amount = 238000 WHERE variant_id = '{fx.ProductId}' AND currency = 'COP'"));

        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await DrainAsync(fx.Factory);

        Assert.Equal(lines, await LinesAsync(fx.Factory, created.Id));
        Assert.Equal(300_000m, (await GetAsync(fx, created.Id)).Total);
    }

    // CA-8: el evento repetido no hace nada.
    [Fact]
    public async Task ProcessingTheEventTwiceChangesNothingTheSecondTime()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        var created = await DraftAsync(fx, customer.Id);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await DrainAsync(fx.Factory);
        var first = await GetAsync(fx, created.Id);

        await PublishChangedAsync(fx, customer.Id);
        await DrainAsync(fx.Factory);

        var second = await GetAsync(fx, created.Id);
        Assert.Equal((first.Version, first.UpdatedAt, first.Total), (second.Version, second.UpdatedAt, second.Total));
        Assert.Single(await SystemEditsAsync(fx, created.Id));
        Assert.Single(await AuditActionsAsync(fx, created.Id), action => action == CustomerTaxDataApplier.AuditAction);
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // CA-8: en desorden, gana lo vigente, porque se relee al cliente.
    [Fact]
    public async Task TwoChangesProcessedOutOfOrderEndInTheCurrentData()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx, withholdings: [fx.Retefuente]);
        var created = await DraftAsync(fx, customer.Id);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true, withholdings: [fx.Servicios]);
        // El primero que se publicó queda de último en la cola.
        var ids = await ChangedMessageIdsAsync(fx, customer.Id);
        Assert.Equal(2, ids.Count);
        var oldest = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture);
        Assert.Equal(1, await ExecuteSqlAsync(
            fx.Factory, $"UPDATE platform.outbox_messages SET occurred_at = '{oldest}' WHERE id = '{ids[1]}'"));

        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((true, 100_000m, 4_000m), (saved.CustomerVatSurplus, saved.Total, saved.RetentionAmount));
        Assert.Equal(created.Version + 1, saved.Version);
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // CA-9.
    [Fact]
    public async Task AfterAMergeTheMovedDraftFollowsTheSurvivor()
    {
        var fx = await SetUpAsync(
            await sharedHost.StartTestAsync(), [.. ManagerPermissions, CustomersPermissions.CustomerMerge]);
        var survivor = await CustomerAsync(fx, vatSurplus: true);
        var merged = await CustomerAsync(fx);
        var created = await DraftAsync(fx, merged.Id);
        await MergeAsync(fx, survivor.Id, merged.Id);

        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((survivor.Id, true, 100_000m), (saved.ClientId, saved.CustomerVatSurplus, saved.Total));
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // Spec 902, CA-3: el consumidor tiene la fila del borrador y no ha guardado; la fusión, que le cambia el cliente sin subir la
    // versión, espera su commit. Host propio: deriva el host para frenar al consumidor justo antes de guardar.
    [Fact]
    public async Task AMergeWaitsForTheConsumerThatHoldsTheDraft()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var gate = new SaveGate();
        var interceptor = new HoldSaveInterceptor(gate);
        await using var draining = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(interceptor))));
        var fx = await SetUpAsync(factory, [.. ManagerPermissions, CustomersPermissions.CustomerMerge]);
        var survivor = await CustomerAsync(fx);
        var merged = await CustomerAsync(fx);
        var draft = await DraftAsync(fx, merged.Id);
        await DrainAsync(factory);
        await ChangeCustomerAsync(fx, merged, vatSurplus: true);

        gate.Armed = true;
        var consumer = Task.Run(() => DrainAsync(draining), Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        var merge = Task.Run(() => MergeAsync(fx, survivor.Id, merged.Id), Ct);
        await FinishedOrWaitingOnALockAsync(merge, database.GetConnectionString());
        var mergeWaited = !merge.IsCompleted;
        gate.Release();
        await Task.WhenAll(consumer, merge).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await DrainAsync(factory);

        Assert.True(mergeWaited, "The merge moved the draft while the consumer had not saved it.");
        var saved = await GetAsync(fx, draft.Id);
        Assert.Equal((survivor.Id, false, 119_000m), (saved.ClientId, saved.CustomerVatSurplus, saved.Total));
        Assert.Equal(0, await PendingAsync(factory, fx.TenantId));
    }

    [Fact]
    public async Task AnOpenEditorGetsAConflictAfterTheSync()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        var open = await DraftAsync(fx, customer.Id);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await DrainAsync(fx.Factory);

        using var response = await PutAsync(fx, open, Body(open) with { Notes = "Escrito con el borrador abierto" });

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.PreconditionFailed, $"{(int)response.StatusCode} {text}");
        Assert.Contains("concurrency.conflict", text, StringComparison.Ordinal);
    }

    // Un borrador que choca no frena a los demás: el mensaje queda pendiente y el reintento termina. Host propio: deriva el host para
    // meter el interceptor que provoca el conflicto de versión al guardar.
    [Fact]
    public async Task ADraftSavedMeanwhileIsRetriedAndTheOthersAreUpdated()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var interceptor = new ConcurrentSaveInterceptor();
        await using var draining = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(interceptor))));
        var fx = await SetUpAsync(factory);
        var customer = await CustomerAsync(fx);
        var older = await DraftAsync(fx, customer.Id);
        var newer = await DraftAsync(fx, customer.Id);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true);

        interceptor.Armed = true;
        await DrainAsync(draining);

        Assert.False(interceptor.Armed);
        var skipped = await GetAsync(fx, older.Id);
        Assert.Equal((false, 119_000m, older.Version), (skipped.CustomerVatSurplus, skipped.Total, skipped.Version));
        Assert.Equal(100_000m, (await GetAsync(fx, newer.Id)).Total);
        Assert.Equal(1, await PendingAsync(factory, fx.TenantId));

        Assert.Equal(1, await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.inbox_messages SET claimed_until = now() - interval '1 minute' WHERE consumer = '{Consumer}' AND processed_at IS NULL"));
        await DrainAsync(draining);

        Assert.Equal(100_000m, (await GetAsync(fx, older.Id)).Total);
        Assert.Single(await SystemEditsAsync(fx, newer.Id));
        Assert.Equal(0, await PendingAsync(factory, fx.TenantId));
    }

    // Dos réplicas: A leyó el borrador y al cliente con excedente y no ha guardado; el cliente vuelve atrás y B procesa el segundo
    // evento. B no ve cambio (el borrador sigue en la versión 1), así que sin candado marcaba su evento y A guardaba encima el dato
    // viejo, sin conflicto y sin nada pendiente. Host propio: deriva el host para frenar a A justo antes de guardar.
    [Fact]
    public async Task ASecondReplicaWaitsForTheFirstToSaveBeforeReadingTheDraft()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var gate = new SaveGate();
        var interceptor = new HoldSaveInterceptor(gate);
        await using var first = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(interceptor))));
        var fx = await SetUpAsync(factory);
        var customer = await CustomerAsync(fx);
        var draft = await DraftAsync(fx, customer.Id);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true);

        gate.Armed = true;
        var replicaA = Task.Run(() => DrainAsync(first), Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await ChangeCustomerAsync(fx, customer, vatSurplus: false);
        var replicaB = Task.Run(() => DrainAsync(factory), Ct);
        await FinishedOrWaitingOnALockAsync(replicaB, database.GetConnectionString());
        gate.Release();
        await Task.WhenAll(replicaA, replicaB).WaitAsync(TimeSpan.FromSeconds(60), Ct);

        var stored = await GetAsync(fx, draft.Id);
        Assert.Equal((false, 119_000m), (stored.CustomerVatSurplus, stored.Total));
        Assert.Equal(0, await PendingAsync(factory, fx.TenantId));
    }

    // Spec 902, CA-4: el reclamo dura 2 minutos; al guardar el undécimo borrador ya se renovó. El primer guardado lo deja vencido a
    // propósito, así que sólo una renovación lo devuelve al futuro. Host propio: deriva el host para mirar entre guardados.
    [Fact]
    public async Task AManyDraftsCustomerKeepsItsClaimAlive()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var aliveAtTheEleventh = false;
        var interceptor = new OnSaveInterceptor(async (save, token) =>
        {
            if (save == 1)
            {
                Assert.Equal(1, await ExecuteSqlAsync(
                    factory,
                    $"UPDATE quotations.inbox_messages SET claimed_until = now() - interval '1 hour' WHERE consumer = '{Consumer}'"));
            }
            else if (save == 11)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
                aliveAtTheEleventh = await db.Database
                    .SqlQuery<bool>($"SELECT claimed_until > now() AS \"Value\" FROM quotations.inbox_messages WHERE consumer = {Consumer}")
                    .SingleAsync(token);
            }
        });
        await using var draining = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(interceptor))));
        var fx = await SetUpAsync(factory);
        var customer = await CustomerAsync(fx);
        for (var index = 0; index < 11; index++)
        {
            await DraftAsync(fx, customer.Id);
        }

        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await DrainAsync(draining);

        Assert.Equal(11, interceptor.Saves);
        Assert.True(aliveAtTheEleventh);
        Assert.Equal(0, await PendingAsync(factory, fx.TenantId));
    }

    // Spec 902, CA-4: si otra réplica ya reclamó el mensaje, ésta deja de recorrer y no lo marca.
    [Fact]
    public async Task AReplicaThatLostItsClaimStopsAndLeavesTheMessageUnprocessed()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var interceptor = new OnSaveInterceptor(async (save, token) =>
        {
            if (save == 1)
            {
                Assert.Equal(1, await ExecuteSqlAsync(
                    factory,
                    $"UPDATE quotations.inbox_messages SET attempts = attempts + 1 WHERE consumer = '{Consumer}'"));
            }
        });
        await using var draining = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(interceptor))));
        var fx = await SetUpAsync(factory);
        var customer = await CustomerAsync(fx);
        for (var index = 0; index < 11; index++)
        {
            await DraftAsync(fx, customer.Id);
        }

        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        await DrainAsync(draining);

        Assert.Equal(10, interceptor.Saves);
        Assert.Equal(1, await PendingAsync(factory, fx.TenantId));
    }

    // Spec 902, CA-1: quien escribe ya leyó al cliente y todavía no guarda; la ficha cambia y el consumidor procesa el evento. El
    // escritor se frena en la unidad de trabajo, antes de que el guardado tome sus candados: así sólo lo espera quien lo tomó antes
    // de leer.
    [Fact]
    public async Task ADraftCreatedWhileTheCustomerIsEditedEndsWithTheCurrentData()
    {
        await using var race = await WriterRace.StartAsync();
        var fx = race.Fx;
        var customer = await CustomerAsync(fx);
        await DrainAsync(fx.Factory);

        var created = await race.RunAsync(
            async () =>
            {
                using var response = await race.Writer.PostAsJsonAsync(
                    QuotationsUrl(fx.TenantId),
                    new CreateQuotationRequest(
                        customer.Id, ValidUntil: null, PaymentMethod: null, Notes: null, Parties: null, fx.Account,
                        Items: [new QuotationEditItemRequest(fx.ProductId, 1m)]),
                    Ct);
                return await ReadAsync(response, HttpStatusCode.Created);
            },
            () => ChangeCustomerAsync(fx, customer, vatSurplus: true));

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((true, 100_000m), (saved.CustomerVatSurplus, saved.Total));
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    [Fact]
    public async Task AnExternalDraftCreatedWhileTheCustomerIsEditedEndsWithTheCurrentData()
    {
        await using var race = await WriterRace.StartAsync();
        var fx = race.Fx;
        var customer = await CustomerAsync(fx);
        var advisorId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(fx.Factory, fx.TenantId, fx.OwnerUserId);
        await DrainAsync(fx.Factory);

        var created = await race.RunAsync(
            async () =>
            {
                await using var scope = race.WriterHost.Services.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<IExternalQuotationWriter>().CreateDraftAsync(
                    new ExternalQuotationDraft(
                        fx.TenantId, customer.Id, advisorId, fx.Account, [new QuotationItemAddition(fx.ProductId, 1m)],
                        Notes: null, ExternalKey: "ai:job-902:call-1"),
                    Ct);
            },
            () => ChangeCustomerAsync(fx, customer, vatSurplus: true));

        var saved = await GetAsync(fx, created.QuotationId);
        Assert.Equal((true, 100_000m), (saved.CustomerVatSurplus, saved.Total));
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    [Fact]
    public async Task ADraftMovedToACustomerBeingEditedEndsWithItsCurrentData()
    {
        await using var race = await WriterRace.StartAsync();
        var fx = race.Fx;
        var previous = await CustomerAsync(fx);
        var next = await CustomerAsync(fx);
        var draft = await DraftAsync(fx, previous.Id);
        await DrainAsync(fx.Factory);

        await race.RunAsync(
            async () =>
            {
                using var response = await race.Writer.PutAsJsonAsync(
                    $"{QuotationsUrl(fx.TenantId)}/{draft.Id}/client", new ChangeQuotationClientRequest(next.Id), Ct);
                return await ReadAsync(response);
            },
            () => ChangeCustomerAsync(fx, next, vatSurplus: true));

        var saved = await GetAsync(fx, draft.Id);
        Assert.Equal((next.Id, true, 100_000m), (saved.ClientId, saved.CustomerVatSurplus, saved.Total));
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // Sin empresa el borrador no tiene municipio, así que el consumidor no le ve cambio: si no espera al guardado que le pone la
    // empresa (que ya leyó que el cliente no es agente), la ReteICA no llega nunca.
    [Fact]
    public async Task ADraftSavedWithANewCompanyWhileTheCustomerIsEditedEndsWithTheCurrentData()
    {
        await using var race = await WriterRace.StartAsync();
        var fx = race.Fx;
        var customer = await CustomerAsync(fx);
        var empty = await CreateQuotationAsync(fx.Client, fx.TenantId, customer.Id);
        using var added = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{empty.Id}/items", new AddQuotationItemRequest(fx.ProductId, 1m), Ct);
        var draft = await ReadAsync(added, HttpStatusCode.Created);
        await DrainAsync(fx.Factory);

        await race.RunAsync(
            async () =>
            {
                using var response = await SendAsync(
                    race.Writer, HttpMethod.Put, $"{QuotationsUrl(fx.TenantId)}/{draft.Id}",
                    Body(draft) with { BillingAccount = fx.Account },
                    ifMatch: draft.Version.ToString(CultureInfo.InvariantCulture));
                return await ReadAsync(response);
            },
            async () =>
            {
                await SetWithholdingAgentAsync(fx.Factory, fx.TenantId, customer.Id, fx.City.CityId);
                await PublishChangedAsync(fx, customer.Id);
            });

        var saved = await GetAsync(fx, draft.Id);
        var row = Assert.Single(saved.Withholdings);
        Assert.Equal((fx.ReteIca, 966m), (row.TaxRateId, row.Amount));
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // Spec 902: el guardado ya cargó la cotización y todavía no tiene el candado; una fusión le cambia el cliente sin subir la
    // versión. Guardar encima dejaría los datos del fusionado.
    [Fact]
    public async Task ASaveThatLoadedTheDraftBeforeAMergeGetsAConflict()
    {
        await using var race = await WriterRace.StartAsync([.. ManagerPermissions, CustomersPermissions.CustomerMerge]);
        var fx = race.Fx;
        var survivor = await CustomerAsync(fx, vatSurplus: true);
        var merged = await CustomerAsync(fx);
        var draft = await DraftAsync(fx, merged.Id);
        await DrainAsync(fx.Factory);

        var (status, text) = await race.RunBeforeLockAsync(
            async () =>
            {
                using var response = await SendAsync(
                    race.Writer, HttpMethod.Put, $"{QuotationsUrl(fx.TenantId)}/{draft.Id}",
                    Body(draft) with { Notes = "Escrito antes de la fusión" },
                    ifMatch: draft.Version.ToString(CultureInfo.InvariantCulture));
                return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            },
            () => MergeAsync(fx, survivor.Id, merged.Id));
        await DrainAsync(fx.Factory);

        Assert.True(status == HttpStatusCode.PreconditionFailed, $"{(int)status} {text}");
        Assert.Contains("concurrency.conflict", text, StringComparison.Ordinal);
        var saved = await GetAsync(fx, draft.Id);
        Assert.Equal((survivor.Id, true, 100_000m), (saved.ClientId, saved.CustomerVatSurplus, saved.Total));
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // Spec 902: un trabajo de IA pide varios borradores en un solo scope, y el segundo no puede usar el cliente que leyó el primero.
    [Fact]
    public async Task TheSecondAgentDraftOfAJobUsesTheCurrentCustomerData()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        var advisorId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(fx.Factory, fx.TenantId, fx.OwnerUserId);
        var account = new AgentBillingAccount(
            fx.Account.CompanyId, fx.Account.BankName!, fx.Account.AccountNumber!, fx.Account.Currency!);
        await using var job = fx.Factory.Services.CreateAsyncScope();
        var drafts = job.ServiceProvider.GetRequiredService<IAiQuotationDrafts>();
        AiQuotationDraftRequest Request(string key) =>
            new(fx.TenantId, customer.Id, advisorId, account, [new AiQuotationDraftLine(fx.ProductId, 1)], null, key);
        var first = await drafts.CreateAsync(Request("ai:job-902:first"), Ct);
        Assert.Equal(AiQuotationDraftStatus.Created, first.Status);

        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        var second = await drafts.CreateAsync(Request("ai:job-902:second"), Ct);

        // Sin vaciar el lote: lo que se mira es con qué datos nació.
        var page = await fx.Client.GetFromJsonAsync<QuotationsPageResponse>(
            $"{QuotationsUrl(fx.TenantId)}?clientId={customer.Id}", Ct);
        Assert.NotNull(page);
        var saved = await GetAsync(fx, page.Items.Single(item => item.QuotationNumber == second.QuotationNumber).Id);
        Assert.Equal((true, 100_000m), (saved.CustomerVatSurplus, saved.Total));
    }

    private static async Task MergeAsync(Fixture fx, Guid survivorId, Guid mergedId)
    {
        var customersUrl = $"/api/v1/tenants/{fx.TenantId}/customers";
        var preview = await fx.Client.GetFromJsonAsync<JsonElement>(
            $"{customersUrl}/{survivorId}/merge-preview?mergedCustomerIds={mergedId}", Ct);
        using var merge = await SendAsync(
            fx.Client, HttpMethod.Post, $"{customersUrl}/{survivorId}/merge", new { mergedCustomerIds = new[] { mergedId } },
            ifMatch: preview.GetProperty("survivor").GetProperty("version").GetInt64().ToString(CultureInfo.InvariantCulture));
        Assert.True(merge.StatusCode == HttpStatusCode.OK, await merge.Content.ReadAsStringAsync(Ct));
    }

    private static async Task FinishedOrWaitingOnALockAsync(Task task, string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", connection);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!task.IsCompleted && (long)(await command.ExecuteScalarAsync(Ct))! == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The task running in parallel neither finished nor waited on a lock.");
            await Task.Delay(50, Ct);
        }
    }

    // Sin IVA el total cabe (900.000.000.000); con IVA no (1.071.000.000.000): reintentar daría lo mismo.
    [Fact]
    public async Task ADraftWhoseTotalDoesNotFitIsSkippedAndTheMessageEnds()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx, vatSurplus: true);
        var huge = await DraftAsync(fx, customer.Id, quantity: 9_000_000m);
        Assert.Equal(900_000_000_000m, huge.Total);
        var small = await DraftAsync(fx, customer.Id);

        await ChangeCustomerAsync(fx, customer, vatSurplus: false);
        await DrainAsync(fx.Factory);

        var skipped = await GetAsync(fx, huge.Id);
        Assert.Equal((huge.Version, true, 900_000_000_000m), (skipped.Version, skipped.CustomerVatSurplus, skipped.Total));
        Assert.Empty(await SystemEditsAsync(fx, huge.Id));
        Assert.Equal(119_000m, (await GetAsync(fx, small.Id)).Total);
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    [Fact]
    public async Task AnEventOfATenantBeingDeletedIsProcessedWithoutEffect()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var customer = await CustomerAsync(fx);
        var created = await DraftAsync(fx, customer.Id);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        var before = await StoredAsync(fx.Factory, [created.Id]);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(fx.Factory.Services, fx.TenantId);

        await DrainAsync(fx.Factory);

        Assert.Equal(before, await StoredAsync(fx.Factory, [created.Id]));
        Assert.DoesNotContain(CustomerTaxDataApplier.AuditAction, await AuditActionsAsync(fx, created.Id));
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    // Spec 901 §3.7: el borrador que ya estaba viejo (su evento nunca salió) lo arregla el script de ops. Préstamo propio: el script
    // lee toda la base.
    [Fact]
    public async Task TheRefreshScriptFixesADraftThatWasAlreadyStale()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var customer = await CustomerAsync(fx);
        var created = await DraftAsync(fx, customer.Id);
        await ChangeCustomerAsync(fx, customer, vatSurplus: true);
        Assert.Equal(1, await ExecuteSqlAsync(
            fx.Factory,
            $"DELETE FROM platform.outbox_messages WHERE event_name = '{ChangedEvent}' AND payload ->> 'customerId' = '{customer.Id}'"));
        await DrainAsync(fx.Factory);
        Assert.Equal(119_000m, (await GetAsync(fx, created.Id)).Total);
        var script = await File.ReadAllTextAsync(RefreshScriptPath(), Ct);
        Assert.EndsWith("ROLLBACK;", script.TrimEnd(), StringComparison.Ordinal);

        // Tal como está en el repo no deja nada.
        await RunScriptAsync(lease.Database.GetConnectionString(), script);
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));

        var committing = $"{script.TrimEnd()[..^"ROLLBACK;".Length]}COMMIT;";
        await RunScriptAsync(lease.Database.GetConnectionString(), committing);
        Assert.Equal(1, await PendingAsync(fx.Factory, fx.TenantId));
        await DrainAsync(fx.Factory);
        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((true, 100_000m, created.Version + 1), (saved.CustomerVatSurplus, saved.Total, saved.Version));

        // Una segunda corrida no cambia nada.
        await RunScriptAsync(lease.Database.GetConnectionString(), committing);
        await DrainAsync(fx.Factory);
        Assert.Equal(saved.Version, (await GetAsync(fx, created.Id)).Version);
        Assert.Equal(0, await PendingAsync(fx.Factory, fx.TenantId));
    }

    private static async Task RunScriptAsync(string connectionString, string script)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(script, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static string RefreshScriptPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "ops", "2026-12-28-refresh-draft-customer-tax.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"ops/2026-12-28-refresh-draft-customer-tax.sql not found above {AppContext.BaseDirectory}.");
    }

    private sealed record Fixture(
        QepApiFactory Factory,
        HttpClient Client,
        Guid TenantId,
        Guid OwnerUserId,
        Guid ProductId,
        QuotationBillingAccountRequest Account,
        CityInDepartment City,
        Guid ReteIca,
        Guid Retefuente,
        Guid Servicios);

    private sealed record Customer(Guid Id, string Identification);

    private static async Task<Fixture> SetUpAsync(QepApiFactory factory, string[]? permissions = null)
    {
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, permissions ?? ManagerPermissions);
        var (city, _) = await EnsureCityIdsInTwoDepartmentsAsync(client);
        var company = await CreateCompanyWithBankAccountAsync(client, tenantId, cityId: city.CityId);
        var vat = await CreateTaxRateAsync(client, tenantId, "IVA 19%", 19);
        var productId = await CreateProductWithScalesAsync(
            client, tenantId, baseCop: 119_000m, scales: NoDiscountScales(), taxRateId: vat);
        var reteIca = await InsertWithholdingRateAsync(
            factory, tenantId, "ReteICA Bogotá", "ReteICA", 0.966m, cityId: city.CityId);
        await AssignCompanyWithholdingRateAsync(factory, tenantId, company.CompanyId, reteIca);
        var retefuente = await InsertWithholdingRateAsync(factory, tenantId, "Retefuente 2,5 %", "Retefuente", 2.5m);
        var servicios = await InsertWithholdingRateAsync(factory, tenantId, "Retefuente servicios 4 %", "Retefuente", 4m);
        return new Fixture(
            factory, client, tenantId, ownerUserId, productId,
            new QuotationBillingAccountRequest(company.CompanyId, company.BankName, company.AccountNumber, company.Currency),
            city, reteIca, retefuente, servicios);
    }

    private static async Task<Customer> CustomerAsync(
        Fixture fx, bool vatSurplus = false, IReadOnlyList<Guid>? withholdings = null)
    {
        var identification = $"900.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-1";
        var id = await CreateActiveCustomerAsync(
            fx.Client, fx.TenantId, identification, vatSurplus: vatSurplus, withholdingTaxRateIds: withholdings);
        return new Customer(id, identification);
    }

    private static Task ChangeCustomerAsync(
        Fixture fx, Customer customer, bool vatSurplus, IReadOnlyList<Guid>? withholdings = null) =>
        UpdateCustomerRetentionAsync(
            fx.Client, fx.TenantId, customer.Id, customer.Identification, withRetention: false, vatSurplus,
            withholdingTaxRateIds: withholdings);

    private static async Task<QuotationResponse> DraftAsync(Fixture fx, Guid clientId, decimal quantity = 1m)
    {
        var quotation = await CreateQuotationAsync(fx.Client, fx.TenantId, clientId, billingAccount: fx.Account);
        using var response = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{quotation.Id}/items", new AddQuotationItemRequest(fx.ProductId, quantity), Ct);
        return await ReadAsync(response, HttpStatusCode.Created);
    }

    private static async Task<Guid> ProjectQuotationAsync(Fixture fx, Guid clientId)
    {
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(fx.Factory, fx.TenantId, fx.OwnerUserId);
        var (estimatorId, _) = await SeedProjectMemberAsync(fx.Factory, fx.TenantId, "Estela Estimadora");
        await SaveProjectRolesAsync(fx.Client, fx.TenantId);
        using var response = await fx.Client.PostAsJsonAsync(
            $"{ProjectsUrl(fx.TenantId)}/quotations",
            new
            {
                clientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal para que los pacientes agenden sus citas.",
                leadMemberId = leadId,
                estimatorMemberId = estimatorId,
                promisedOn = "2027-02-01",
            },
            Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
        using var body = JsonDocument.Parse(text);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    // Completa: una parte incompleta no deja guardar.
    private static QuotationPartiesRequest OwnBilling(Fixture fx, IReadOnlyList<Guid> withholdingTaxRateIds) =>
        new(
            new QuotationPartyRequest(
                "Sede administrativa", "1020304050", "3001234567", "sede@verde.co", "Calle 80 # 10-20",
                fx.City.DepartmentId, fx.City.CityId, PersonType: "Natural", IdentificationType: "CC", Country: "CO"),
            null,
            BillingVatSurplus: false,
            BillingWithholdingTaxRateIds: withholdingTaxRateIds);

    private static SaveQuotationRequest Body(QuotationResponse quotation, QuotationPartiesRequest? parties = null) =>
        new(
            quotation.ValidUntil,
            quotation.PaymentMethod,
            quotation.Notes,
            parties,
            quotation.BillingAccount is { } billing
                ? new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency)
                : null,
            [.. quotation.Items.Select(item => new QuotationEditItemRequest(item.VariantId, item.Quantity))]);

    private static Task<HttpResponseMessage> PutAsync(Fixture fx, QuotationResponse quotation, SaveQuotationRequest body) =>
        SendAsync(
            fx.Client, HttpMethod.Put, $"{QuotationsUrl(fx.TenantId)}/{quotation.Id}", body,
            ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));

    private static async Task<QuotationResponse> GetAsync(Fixture fx, Guid quotationId)
    {
        using var response = await fx.Client.GetAsync($"{QuotationsUrl(fx.TenantId)}/{quotationId}", Ct);
        return await ReadAsync(response);
    }

    private static async Task<QuotationResponse> ReadAsync(
        HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {text}");
        var quotation = JsonSerializer.Deserialize<QuotationResponse>(text, JsonSerializerOptions.Web);
        Assert.NotNull(quotation);
        return quotation;
    }

    private static async Task<decimal> ListedTotalAsync(Fixture fx, Guid clientId, Guid quotationId)
    {
        var page = await fx.Client.GetFromJsonAsync<QuotationsPageResponse>(
            $"{QuotationsUrl(fx.TenantId)}?clientId={clientId}", Ct);
        Assert.NotNull(page);
        return page.Items.Single(item => item.Id == quotationId).Total;
    }

    // Las entradas del historial sin miembro: las que escribe el sistema.
    private static async Task<IReadOnlyList<QuotationHistoryEntryDto>> SystemEditsAsync(Fixture fx, Guid quotationId)
    {
        var history = await fx.Client.GetFromJsonAsync<QuotationHistoryResponse>(
            $"{QuotationsUrl(fx.TenantId)}/{quotationId}/history", Ct);
        Assert.NotNull(history);
        return [.. history.Items.Where(item => item.EventType == "Edited" && item.MemberId is null)];
    }

    private static async Task<IReadOnlyList<string>> AuditActionsAsync(Fixture fx, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(fx.Factory, "platform.audit.recorded.v1"))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => ActionOf(message.PayloadJson))];

    private static string ActionOf(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.GetProperty("action").GetString()!;
    }

    // Lo guardado, leído sin pasar por la API (la eliminada y la de una empresa en eliminación ya no se sirven).
    private static async Task<IReadOnlyList<(Guid, long, bool, decimal, decimal, DateTimeOffset)>> StoredAsync(
        QepApiFactory factory, IReadOnlyList<Guid> quotationIds)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var rows = new List<(Guid, long, bool, decimal, decimal, DateTimeOffset)>();
        foreach (var id in quotationIds)
        {
            var stored = await db.Quotations.AsNoTracking().SingleAsync(candidate => candidate.Id == new QuotationId(id), Ct);
            rows.Add((id, stored.Version, stored.CustomerVatSurplus, stored.Total, stored.RetentionAmount, stored.UpdatedAt));
        }

        return rows;
    }

    private static async Task<(long Version, decimal Total, decimal Retention)> OrderAsync(Fixture fx, Guid quotationId)
    {
        var detail = await fx.Client.GetFromJsonAsync<JsonElement>($"{QuotationsUrl(fx.TenantId)}/{quotationId}/order", Ct);
        var order = detail.GetProperty("order");
        return (
            order.GetProperty("version").GetInt64(),
            order.GetProperty("total").GetDecimal(),
            order.GetProperty("retentionAmount").GetDecimal());
    }

    private static async Task<IReadOnlyList<(decimal, decimal, decimal, int)>> LinesAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var stored = await db.Quotations
            .AsNoTracking()
            .Include(candidate => candidate.Items)
            .SingleAsync(candidate => candidate.Id == new QuotationId(quotationId), Ct);
        return [.. stored.Items.Select(item => (item.Quantity, item.UnitPrice, item.DiscountPercentage, item.TaxPercentage))];
    }

    // El mensaje escrito a mano con el contrato de Customers, como lo dejaría su outbox.
    private static async Task PublishChangedAsync(Fixture fx, Guid customerId)
    {
        var json = JsonSerializer.Serialize(new { tenantId = fx.TenantId, customerId });
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({Guid.CreateVersion7()}, {ChangedEvent}, CAST({json} AS jsonb), {customerId.ToString("D")}, now(), 0)
            """,
            Ct);
    }

    private static async Task<IReadOnlyList<Guid>> ChangedMessageIdsAsync(Fixture fx, Guid customerId)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var customer = customerId.ToString("D");
        return await db.Database
            .SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM platform.outbox_messages
                WHERE event_name = {ChangedEvent} AND payload ->> 'customerId' = {customer}
                ORDER BY occurred_at
                """)
            .ToListAsync(Ct);
    }

    private static async Task DrainAsync(WebApplicationFactory<Program> factory)
    {
        var processor = factory.Services.GetRequiredService<QuotationsCustomerEventsProcessor>();
        while (await processor.ProcessBatchAsync(Ct))
        {
        }
    }

    private static async Task<int> PendingAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var tenant = tenantId.ToString("D");
        return (await db.Database
            .SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages m
                WHERE m.event_name = {ChangedEvent} AND m.payload ->> 'tenantId' = {tenant}
                  AND NOT EXISTS (SELECT 1 FROM quotations.inbox_messages i
                                  WHERE i.message_id = m.id AND i.consumer = {Consumer} AND i.processed_at IS NOT NULL)
                """)
            .ToListAsync(Ct)).Single();
    }

    // Frena al primero que pase, hasta Release, una vez.
    private sealed class SaveGate
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Armed { get; set; }

        public Task Reached => reached.Task;

        public void Release() => released.TrySetResult();

        public async Task PassAsync(CancellationToken cancellationToken)
        {
            if (!Armed)
            {
                return;
            }

            Armed = false;
            reached.SetResult();
            await released.Task.WaitAsync(cancellationToken);
        }
    }

    // La puerta antes del guardado de un borrador que ya existe.
    private sealed class HoldSaveInterceptor(SaveGate gate) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Quotation>().Any(entry => entry.State == EntityState.Modified))
            {
                await gate.PassAsync(cancellationToken);
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class GatedUnitOfWork(IQuotationsUnitOfWork inner, SaveGate beforeSave, SaveGate beforeLock)
        : IQuotationsUnitOfWork
    {
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            await beforeSave.PassAsync(cancellationToken);
            return await inner.SaveChangesAsync(cancellationToken);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            inner.BeginTransactionAsync(cancellationToken);

        public async Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken)
        {
            await beforeLock.PassAsync(cancellationToken);
            await inner.HoldCustomerReferenceAsync(tenantId, customerId, cancellationToken);
        }

        public void DiscardPendingChanges() => inner.DiscardPendingChanges();
    }

    // Una base propia con el host sin decorar (fixture, ficha y consumidor) y otro derivado sobre ella, el del escritor que se frena.
    private sealed class WriterRace : IAsyncDisposable
    {
        private readonly TestDatabase database;
        private readonly QepApiFactory factory;
        private readonly SaveGate beforeSave = new();
        private readonly SaveGate beforeLock = new();

        private WriterRace(TestDatabase database)
        {
            this.database = database;
            factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
            WriterHost = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                var real = services.Single(service => service.ServiceType == typeof(IQuotationsUnitOfWork)).ImplementationType!;
                services.RemoveAll<IQuotationsUnitOfWork>();
                services.AddScoped<IQuotationsUnitOfWork>(provider =>
                    new GatedUnitOfWork(
                        (IQuotationsUnitOfWork)ActivatorUtilities.CreateInstance(provider, real), beforeSave, beforeLock));
            }));
        }

        public WebApplicationFactory<Program> WriterHost { get; }

        public Fixture Fx { get; private set; } = null!;

        public HttpClient Writer { get; private set; } = null!;

        public static async Task<WriterRace> StartAsync(string[]? permissions = null)
        {
            var race = new WriterRace(await StartDatabaseAsync());
            try
            {
                race.Fx = await SetUpAsync(race.factory, permissions);
                race.Writer = race.WriterHost.CreateClient();
                foreach (var header in race.Fx.Client.DefaultRequestHeaders)
                {
                    race.Writer.DefaultRequestHeaders.Add(header.Key, header.Value);
                }
            }
            catch
            {
                await race.DisposeAsync();
                throw;
            }

            return race;
        }

        /// <summary>El escritor llega a guardar y espera; corre <paramref name="edit"/>; el consumidor vacía el lote en paralelo
        /// hasta terminar o quedar esperando un candado; se suelta el escritor.</summary>
        public async Task<T> RunAsync<T>(Func<Task<T>> write, Func<Task> edit)
        {
            var writing = await PauseAsync(beforeSave, write);
            await edit();
            var consumer = Task.Run(() => DrainAsync(factory), Ct);
            await FinishedOrWaitingOnALockAsync(consumer, database.GetConnectionString());
            beforeSave.Release();
            await consumer.WaitAsync(TimeSpan.FromSeconds(60), Ct);
            return await writing.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        }

        /// <summary>El escritor ya cargó la cotización y todavía no pide el candado del cliente; corre <paramref name="meanwhile"/> y
        /// se suelta.</summary>
        public async Task<T> RunBeforeLockAsync<T>(Func<Task<T>> write, Func<Task> meanwhile)
        {
            var writing = await PauseAsync(beforeLock, write);
            await meanwhile();
            beforeLock.Release();
            return await writing.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        }

        private static async Task<Task<T>> PauseAsync<T>(SaveGate gate, Func<Task<T>> write)
        {
            gate.Armed = true;
            var writing = Task.Run(write, Ct);
            if (await Task.WhenAny(gate.Reached, writing).WaitAsync(TimeSpan.FromSeconds(60), Ct) == writing)
            {
                await writing;
                Assert.Fail("The writer finished without reaching the gate.");
            }

            return writing;
        }

        public async ValueTask DisposeAsync()
        {
            beforeSave.Release();
            beforeLock.Release();
            Writer?.Dispose();
            await WriterHost.DisposeAsync();
            await factory.DisposeAsync();
            await database.DisposeAsync();
        }
    }

    // Llama a la acción antes de cada guardado de un borrador, con su número desde 1.
    private sealed class OnSaveInterceptor(Func<int, CancellationToken, Task> onSave) : SaveChangesInterceptor
    {
        public int Saves { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Quotation>().Any(entry => entry.State == EntityState.Modified))
            {
                await onSave(++Saves, cancellationToken);
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    // Un conflicto de versión al guardar: justo antes de que el consumidor guarde un borrador, le sube la versión, una vez. En su
    // misma transacción, porque desde otra conexión esperaría el candado de la fila (y el rollback deshace también la subida).
    private sealed class ConcurrentSaveInterceptor : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var saving = eventData.Context?.ChangeTracker.Entries<Quotation>()
                .FirstOrDefault(entry => entry.State == EntityState.Modified);
            if (Armed && saving is not null)
            {
                Armed = false;
                await eventData.Context!.Database.ExecuteSqlAsync(
                    $"UPDATE quotations.quotations SET version = version + 1 WHERE id = {saving.Entity.Id.Value}",
                    cancellationToken);
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
