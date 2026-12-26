using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Infrastructure.Persistence;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.PublicProjectApprovalApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.SendProjectQuotationApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La lista de cotizaciones de proyecto por HTTP (spec 777), contra Postgres real: lo que trae cada fila, la búsqueda por cliente y
/// los órdenes. Cada prueba usa su propio tenant, así que el host compartido sigue sirviendo. Datos de seed del harness y textos
/// inventados.
/// </summary>
public sealed class ProjectQuotationListApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static Task<ProjectQuotationRef> NewAsync(Setup setup, string? promisedOn) =>
        NewAsync(setup, setup.ClientId, "Portal de pacientes", promisedOn);

    private static async Task<ProjectQuotationRef> NewAsync(Setup setup, Guid clientId, string name, string? promisedOn = null)
    {
        var created = await CreateAsync(
            setup.Manager,
            setup.TenantId,
            new
            {
                clientId,
                name,
                clientRequest = "Pedido del cliente",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn,
            });
        return new ProjectQuotationRef(created.Id, created.QuotationNumber);
    }

    private sealed record ProjectQuotationRef(Guid Id, string Number);

    private static async Task<JsonElement> ListAsync(HttpClient client, Guid tenantId, string query = "")
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{QuotationsOf(tenantId)}{query}");
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static Guid[] Ids(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid())];

    // CA-4: el orden es total (los empates van por id), así que paginar de a una fila no repite ni salta ninguna. Los ids son UUID
    // v7: entre empatadas, el orden por id es el de creación.
    [Fact]
    public async Task EverySortPutsNullsLastAndPagesWithoutRepeatingNorSkipping()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var march = await NewAsync(setup, "2027-03-01");
        var undated = await NewAsync(setup, null);
        var february = await NewAsync(setup, "2027-02-01");
        var februaryToo = await NewAsync(setup, "2027-02-01");
        var undatedToo = await NewAsync(setup, null);
        await SetValidUntilAsync(setup, march.Id, "2027-04-10");
        await SetValidUntilAsync(setup, undated.Id, "2027-04-01");
        await SetValidUntilAsync(setup, februaryToo.Id, "2027-04-01");

        var expected = new Dictionary<string, Guid[]>
        {
            ["?sort=promised"] = [february.Id, februaryToo.Id, march.Id, undated.Id, undatedToo.Id],
            ["?sort=validUntil"] = [undated.Id, februaryToo.Id, march.Id, february.Id, undatedToo.Id],
            ["?sort=created"] = [undatedToo.Id, februaryToo.Id, february.Id, undated.Id, march.Id],
            [string.Empty] = [undatedToo.Id, februaryToo.Id, february.Id, undated.Id, march.Id],
        };
        foreach (var (query, order) in expected)
        {
            var whole = Ids(await ListAsync(setup.Manager, setup.TenantId, query));
            var paged = new List<Guid>();
            for (var page = 1; page <= order.Length; page++)
            {
                var separator = query.Length == 0 ? "?" : "&";
                paged.AddRange(Ids(await ListAsync(setup.Manager, setup.TenantId, $"{query}{separator}page={page}&pageSize=1")));
            }

            Assert.Equal(order, whole);
            Assert.Equal(order, paged);
        }
    }

    [Fact]
    public async Task TheSearchAlsoFindsByCustomerName()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var clinic = await CreateActiveCustomerAsync(setup.Manager, setup.TenantId, name: "Clínica del Norte");
        var hardware = await CreateActiveCustomerAsync(setup.Manager, setup.TenantId, name: "Ferretería El Tornillo");
        var portal = await NewAsync(setup, clinic, "Portal de pacientes");
        var shop = await NewAsync(setup, hardware, "Tienda en línea");
        var intranet = await NewAsync(setup, clinic, "Intranet de ventas");
        // Otro tenant con un cliente del mismo nombre.
        var other = await ProjectPricingSupport.SetUpAsync(setup.Factory);
        using var ___ = other.Manager;
        using var ____ = other.Estimator;
        var otherClinic = await CreateActiveCustomerAsync(other.Manager, other.TenantId, name: "Clínica del Norte");
        await NewAsync(other, otherClinic, "Portal de otra empresa");

        async Task<(Guid[] Ids, int Total)> SearchAsync(string term)
        {
            var page = await ListAsync(setup.Manager, setup.TenantId, $"?search={term}");
            return (Ids(page), page.GetProperty("total").GetInt32());
        }

        var byClient = await SearchAsync("norte");
        Assert.Equal([intranet.Id, portal.Id], byClient.Ids);
        Assert.Equal(2, byClient.Total);
        Assert.Equal(0, (await SearchAsync("%25")).Total);
        Assert.Equal([shop.Id], (await SearchAsync(shop.Number)).Ids);
        Assert.Equal([portal.Id], (await SearchAsync("pacientes")).Ids);
    }

    // CA-1: enviada, la fecha prometida pasada ya no la marca atrasada.
    [Fact]
    public async Task TheRowFollowsTheQuotationFromPriceToSentExpiredAndApproved()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        await SetClientEmailAsync(setup);

        var unpriced = await InPricingAsync(setup);
        await SetPromisedInThePastAsync(setup, unpriced.Id);
        var row = await RowOfAsync(setup, unpriced.Id);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("total").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("sentAt").ValueKind);
        Assert.True(row.GetProperty("overdue").GetBoolean());
        Assert.False(row.GetProperty("expired").GetBoolean());

        var ready = await ReadyAsync(setup);
        await SetPromisedInThePastAsync(setup, ready.Id);
        row = await RowOfAsync(setup, ready.Id);
        Assert.Equal(69_330_000m, row.GetProperty("total").GetProperty("amount").GetDecimal());
        Assert.Equal("COP", row.GetProperty("total").GetProperty("currency").GetString());
        Assert.Equal(InDays(30), row.GetProperty("validUntil").GetString());
        Assert.True(row.GetProperty("overdue").GetBoolean());

        await SentAsync(setup, ready);
        row = await RowOfAsync(setup, ready.Id);
        Assert.Equal((await StoredAsync(setup.Factory, ready.Id)).SentAt, row.GetProperty("sentAt").GetDateTimeOffset());
        Assert.False(row.GetProperty("overdue").GetBoolean());
        Assert.False(row.GetProperty("expired").GetBoolean());
        Assert.False((await DetailAsync(setup, ready.Id)).GetProperty("expired").GetBoolean());

        // Vencida antes de que corra el barrido: sigue en Sent.
        await SetValidUntilAsync(setup, ready.Id, InDays(-1));
        row = await RowOfAsync(setup, ready.Id);
        Assert.Equal("Sent", row.GetProperty("status").GetString());
        Assert.True(row.GetProperty("expired").GetBoolean());
        var detail = await DetailAsync(setup, ready.Id);
        Assert.Equal("Sent", detail.GetProperty("status").GetString());
        Assert.True(detail.GetProperty("expired").GetBoolean());

        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                setup.Factory, $"UPDATE quotations.quotations SET status = 'Expired' WHERE id = '{ready.Id}'"));
        row = await RowOfAsync(setup, ready.Id);
        Assert.True(row.GetProperty("expired").GetBoolean());
        Assert.False(row.GetProperty("overdue").GetBoolean());
        Assert.True((await DetailAsync(setup, ready.Id)).GetProperty("expired").GetBoolean());

        var withOptional = await ReadyAsync(setup);
        using var approve = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{withOptional.Id}/approve",
            new { approvedOn = InDays(0), channel = "Meeting", acceptedOptionalPhaseIds = new[] { setup.Prototype.Mobile } },
            ifMatch: withOptional.Version.ToString(CultureInfo.InvariantCulture));
        await ReadAsync(approve, HttpStatusCode.OK);
        row = await RowOfAsync(setup, withOptional.Id);
        Assert.Equal(78_830_000m, row.GetProperty("total").GetProperty("amount").GetDecimal());
    }

    private static async Task<JsonElement> RowOfAsync(Setup setup, Guid quotationId) =>
        Assert.Single(
            (await ListAsync(setup.Manager, setup.TenantId)).GetProperty("items").EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == quotationId);

    // El detalle se lee como JSON y no con el DTO: un «expired» ausente tiene que fallar, no leerse como false.
    private static async Task<JsonElement> DetailAsync(Setup setup, Guid quotationId)
    {
        using var response = await setup.Manager.GetAsync(
            $"{QuotationsOf(setup.TenantId)}/{quotationId}", TestContext.Current.CancellationToken);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    // Los ayudantes crean la cotización con una fecha futura: se pasa al pasado por SQL sobre el jsonb, sin otro guardado que mueva
    // la versión con la que la prueba sigue.
    private static async Task SetPromisedInThePastAsync(Setup setup, Guid quotationId) =>
        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                setup.Factory,
                "UPDATE quotations.quotations SET project_plan = jsonb_set(project_plan, '{{promisedOn}}', "
                + $"'\"{InDays(-1)}\"') WHERE id = '{quotationId}'"));

    // CA-3: los totales salen de la consulta de la página. Se cuentan los comandos de la base, no llamadas a dobles.
    [Fact]
    public async Task ThePageTakesTheSameQueriesWithOneRowOrThree()
    {
        // Host propio: el contador es un interceptor del DbContext, y el host compartido no lo tiene.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        for (var index = 0; index < 3; index++)
        {
            var quotation = await InPricingAsync(setup);
            await SavePricingAsync(setup, quotation, setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty()));
        }

        var counter = new CommandCounter();
        using var countingFactory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(
            services => services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(counter))));
        using var client = countingFactory.CreateClient();
        foreach (var header in setup.Manager.DefaultRequestHeaders)
        {
            client.DefaultRequestHeaders.Add(header.Key, header.Value);
        }

        async Task<(int Commands, int Rows)> CountAsync(int pageSize)
        {
            var before = counter.Count;
            var page = await ListAsync(client, setup.TenantId, $"?pageSize={pageSize}");
            var rows = page.GetProperty("items").EnumerateArray().ToList();
            Assert.All(rows, row => Assert.Equal(JsonValueKind.Object, row.GetProperty("total").ValueKind));
            return (counter.Count - before, rows.Count);
        }

        await CountAsync(1); // calentamiento
        var one = await CountAsync(1);
        var three = await CountAsync(3);

        Assert.Equal((1, 3), (one.Rows, three.Rows));
        Assert.True(one.Commands > 0);
        Assert.Equal(one.Commands, three.Commands);
    }

    // Sin workers en el host, todo comando que cuenta es de la petición en curso.
    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
