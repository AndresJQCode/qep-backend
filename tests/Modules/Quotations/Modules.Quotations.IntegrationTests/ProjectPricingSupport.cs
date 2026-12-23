using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Lo que comparten las pruebas por HTTP del precio, la vista del cliente y el PDF de una cotización con plan (spec 2026-12-15 de
/// precio): un tenant con el módulo prendido y el caso del prototipo, una cotización pasada a precio, y las lecturas de lo guardado.
/// Datos de seed del harness y textos inventados.
/// </summary>
internal static class ProjectPricingSupport
{
    public const string AuditEvent = "platform.audit.recorded.v1";

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        HttpClient Estimator,
        Guid TenantId,
        Guid LeadId,
        Guid ClientId,
        Guid EstimatorId,
        ProjectPrototype Prototype);

    // Un tenant con el módulo prendido, un cliente activo, los roles y los tipos de servicio del prototipo, el dueño como líder
    // (gestor) y un estimador que sólo lee.
    public static async Task<Setup> SetUpAsync(QepApiFactory factory)
    {
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, estimatorUserId) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var prototype = await ProjectPrototype.SaveAsync(manager, tenantId);
        var estimator = CreateClient(factory, estimatorUserId.ToString(), tenantId.ToString(), ProjectReaderPermissions);
        return new Setup(factory, manager, estimator, tenantId, leadId, clientId, estimatorId, prototype);
    }

    public static string QuotationsOf(Guid tenantId) => $"{ProjectsUrl(tenantId)}/quotations";

    public static async Task<ProjectQuotationDto> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<ProjectQuotationDto>(text, JsonSerializerOptions.Web)!;
    }

    public static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // Una cotización recién creada, con el alcance del prototipo guardado y pasada a precio (versión 3, etapa «Pricing»).
    public static async Task<ProjectQuotationDto> InPricingAsync(Setup setup, bool submit = true)
    {
        var created = await CreateAsync(
            setup.Manager,
            setup.TenantId,
            new
            {
                clientId = setup.ClientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = "2027-02-01",
            });
        if (!submit)
        {
            return created;
        }

        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var scope = await SendAsync(setup.Manager, HttpMethod.Put, $"{url}/scope", setup.Prototype.ScopeBody(), ifMatch: "1");
        var saved = await ReadAsync(scope, HttpStatusCode.OK);
        using var submitted = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/submit-scope", ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));
        return await ReadAsync(submitted, HttpStatusCode.OK);
    }

    public static Task<HttpResponseMessage> PutPricingAsync(
        Setup setup, ProjectQuotationDto quotation, object body, string? evidence = null, HttpClient? client = null) =>
        SendAsync(
            client ?? setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/pricing",
            body,
            evidence,
            ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));

    public static async Task<ProjectQuotationDto> SavePricingAsync(Setup setup, ProjectQuotationDto quotation, object body)
    {
        using var response = await PutPricingAsync(setup, quotation, body);
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    public static async Task<IReadOnlyList<string>> AuditActionsOfAsync(QepApiFactory factory, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, AuditEvent))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("action").GetString()!)];

    // Los eventos del outbox de ese nombre que nombran a esta cotización, ya leídos como JSON.
    public static async Task<IReadOnlyList<JsonElement>> EventsOfAsync(QepApiFactory factory, string eventName, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, eventName))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.Clone())];

    public static async Task<IReadOnlyList<string?>> HistoryDetailsOfAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.QuotationHistoryEntries
            .AsNoTracking()
            .Where(entry => entry.QuotationId == new QuotationId(quotationId))
            .OrderBy(entry => entry.EventAt)
            .Select(entry => entry.Details)
            .ToListAsync(Ct);
    }

    public static async Task<IReadOnlyList<string>> HistoryOfAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.QuotationHistoryEntries
            .AsNoTracking()
            .Where(entry => entry.QuotationId == new QuotationId(quotationId))
            .OrderBy(entry => entry.EventAt)
            .Select(entry => entry.EventType.ToString())
            .ToListAsync(Ct);
    }

    // El documento guardado, leído por donde lo leería quien lo usa: las líneas y los totales de la fila.
    public static async Task<Quotation> StoredAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.Quotations
            .AsNoTracking()
            .Include(value => value.Items)
            .SingleAsync(value => value.Id == new QuotationId(quotationId), Ct);
    }

    // Una cotización con el prototipo al 40/30/30, empresa que cobra IVA y vigencia, en «lista». La comparten la aprobación a mano, el
    // envío por correo y la aprobación del cliente.
    public static async Task<ProjectQuotationDto> ReadyAsync(Setup setup, decimal developmentRate = 120_000m)
    {
        var quotation = await InPricingAsync(setup);
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var saved = await SavePricingAsync(
            setup,
            quotation,
            setup.Prototype.PricingBody(
                setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30), developmentRate: developmentRate));
        using var response = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/ready",
            ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    /// <summary>
    /// El cuerpo del precio con sólo las condiciones que la prueba pide (tarjeta 637): lo serializa a un objeto JSON y le pone cada
    /// <c>(nombre, valor)</c>; un valor nulo escribe <c>null</c>. Lo que no se nombra queda ausente, que es lo que manda el frontend
    /// anterior y lo que el contrato dice que conserva.
    /// </summary>
    public static JsonObject WithTerms(object body, params (string Name, object? Value)[] terms)
    {
        var json = JsonSerializer.SerializeToNode(body, JsonSerializerOptions.Web)!.AsObject();
        foreach (var (name, value) in terms)
        {
            json[name] = value is null ? null : JsonSerializer.SerializeToNode(value, JsonSerializerOptions.Web);
        }

        return json;
    }

    public static string InDays(int days) => TodayInBogota().AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static object AccountOf((Guid CompanyId, string BankName, string AccountNumber, string Currency) company) =>
        new { companyId = company.CompanyId, bankName = company.BankName, accountNumber = company.AccountNumber, currency = company.Currency };

    public static IEnumerable<string> PropertyNamesDeep(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .SelectMany(property => PropertyNamesDeep(property.Value).Prepend(property.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(PropertyNamesDeep),
        _ => [],
    };

    public static readonly string[] PricingWords = ["rate", "price", "suggested", "total", "value", "milestone", "tax"];
}
