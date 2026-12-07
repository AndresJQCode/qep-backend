using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Copiar los módulos de un tenant a otro (spec 2026-12-07) de punta a punta, con el stub de desarrollo. Host propio y no
/// el del pool: necesita un tenant operador configurado.
/// </summary>
public sealed class CopyTenantModulesApiTests
{
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");
    private static readonly string[] OperatorPermissionsOfTheConsole = ["operator.tenants.read", "operator.modules.manage"];

    [Fact]
    public async Task CopyingLeavesTheTargetWithTheEffectiveModulesOfTheSource()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (source, _) = await RegisterAsync(factory);
        var (target, targetOwner) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        await ChangeModulesAsync(client, source, "active", "contract", "pos", "wms");
        await ChangeModulesAsync(client, target, "inactive", "cancellation", "reporting");
        await ChangeModulesAsync(client, target, "active", "contract", "messaging");
        using var member = StubClient(
            factory, targetOwner, target, "reporting.all_advisors.read", "messaging.conversation.read", "advisorship.read");
        var before = await EffectivePermissionsAsync(member, target);
        Assert.DoesNotContain("reporting.all_advisors.read", before);
        Assert.Contains("messaging.conversation.read", before);

        var preview = await GetJsonAsync(client, Url($"tenants/{target}/modules/copy-preview?sourceTenantId={source}"));

        Assert.Equal(
            ["sourceTenantId", "sourceDisplayName", "toActivate", "toDeactivate", "unchanged"],
            preview.EnumerateObject().Select(property => property.Name));
        Assert.Equal(source, preview.GetProperty("sourceTenantId").GetGuid());
        Assert.Equal("Modules Test Org", preview.GetProperty("sourceDisplayName").GetString());
        Assert.Equal(["reporting", "pos", "wms"], Strings(preview.GetProperty("toActivate")));
        Assert.Equal(["messaging"], Strings(preview.GetProperty("toDeactivate")));
        Assert.Equal(
            ["catalog", "customers", "companies", "quotations", "orders", "shopify"],
            Strings(preview.GetProperty("unchanged")));

        var response = await CopyAsync(client, target, new
        {
            sourceTenantId = source,
            activationReason = "courtesy",
            deactivationReason = "cancellation",
            note = "Igual que el piloto",
        });

        var detail = await ReadOkAsync(response);
        Assert.Equal(target, detail.GetProperty("tenantId").GetGuid());
        var modules = detail.GetProperty("modules").EnumerateArray().ToDictionary(
            module => module.GetProperty("key").GetString()!,
            module => (Status: module.GetProperty("status").GetString(), Source: module.GetProperty("source").GetString()));
        Assert.Equal(("active", "signup"), modules["reporting"]);
        Assert.Equal(("active", "operator"), modules["pos"]);
        Assert.Equal(("active", "operator"), modules["wms"]);
        Assert.Equal("inactive", modules["messaging"].Status);   // el origen no lo tiene: se apaga

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            var targetId = new TenantId(target);
            var batch = await dbContext.TenantChanges.AsNoTracking()
                .Where(change => change.TenantId == targetId && change.Note == "Igual que el piloto")
                .ToListAsync(TestContext.Current.CancellationToken);
            Assert.Single(batch.Select(change => change.BatchId).Distinct());
            Assert.Equal(
                [
                    ("messaging", "inactive", ChangeReason.Cancellation),
                    ("pos", "active", ChangeReason.Courtesy),
                    ("reporting", "active", ChangeReason.Courtesy),
                    ("wms", "active", ChangeReason.Courtesy),
                ],
                batch.Select(change => (change.ModuleKey!.Value, change.ToStatus, change.Reason))
                    .OrderBy(change => change.Value, StringComparer.Ordinal));
            var audited = await dbContext.Database.SqlQuery<string>(
                $"SELECT changed_fields::text AS \"Value\" FROM audit.entries WHERE action = 'tenancy.tenant_modules.copied' AND tenant_id = {target}")
                .SingleAsync(TestContext.Current.CancellationToken);
            Assert.Contains("reporting:inactive->active", audited, StringComparison.Ordinal);
            Assert.Contains("wms:none->active", audited, StringComparison.Ordinal);
            Assert.Contains("messaging:active->inactive", audited, StringComparison.Ordinal);
            Assert.Contains("activationReason:courtesy", audited, StringComparison.Ordinal);
            Assert.Contains("deactivationReason:cancellation", audited, StringComparison.Ordinal);
            Assert.Contains($"source:{source}", audited, StringComparison.Ordinal);
        }

        var history = await GetJsonAsync(client, Url($"tenants/{target}/history"));
        var newest = history.GetProperty("items")[0];
        Assert.Equal("module", newest.GetProperty("kind").GetString());
        Assert.Equal(4, newest.GetProperty("changes").GetArrayLength());

        // El origen no cambia: sigue con su único lote.
        Assert.Equal(1, (await GetJsonAsync(client, Url($"tenants/{source}/history"))).GetProperty("total").GetInt32());
        // Los permisos reflejan los módulos nuevos y apagados, y las plantillas de rol de bodega quedan sembradas.
        var after = await EffectivePermissionsAsync(member, target);
        Assert.Contains("reporting.all_advisors.read", after);
        Assert.DoesNotContain("messaging.conversation.read", after);
        var roles = await GetJsonAsync(member, $"/api/v1/tenants/{target}/authorization/roles");
        Assert.Contains("warehouse_supervisor", roles.EnumerateArray().Select(role => role.GetProperty("role").GetString()));

        await AssertProblemAsync(
            await CopyAsync(client, target, new { sourceTenantId = source }),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.no_changes");
        var again = await GetJsonAsync(client, Url($"tenants/{target}/modules/copy-preview?sourceTenantId={source}"));
        Assert.Empty(again.GetProperty("toActivate").EnumerateArray());
        Assert.Empty(again.GetProperty("toDeactivate").EnumerateArray());
    }

    [Fact]
    public async Task TheCopyAndItsPreviewAnswerTheErrorsOfTheContract()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (source, _) = await RegisterAsync(factory);
        var (target, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        var valid = new { sourceTenantId = source, activationReason = "contract", deactivationReason = "cancellation" };

        // 403 desde un tenant que no es el operador, con los permisos inyectados.
        var otherTenantId = Guid.CreateVersion7();
        using var elsewhere = StubClient(factory, Guid.CreateVersion7(), otherTenantId, OperatorPermissionsOfTheConsole);
        var otherBase = $"/api/v1/tenants/{otherTenantId}/operator/tenants/{target}/modules";
        Assert.Equal(HttpStatusCode.Forbidden, (await elsewhere.GetAsync(
            $"{otherBase}/copy-preview?sourceTenantId={source}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await elsewhere.PostAsJsonAsync(
            $"{otherBase}/copy", valid, TestContext.Current.CancellationToken)).StatusCode);
        // Leer no alcanza para copiar.
        using var reader = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, "operator.tenants.read");
        Assert.Equal(HttpStatusCode.Forbidden, (await CopyAsync(reader, target, valid)).StatusCode);

        Assert.Equal(
            ["activationReason", "deactivationReason", "note", "sourceTenantId"],
            await ErrorKeysAsync(await CopyAsync(
                client, target, new { activationReason = "refund", deactivationReason = "refund", note = new string('x', 301) })));
        Assert.Equal(
            ["sourceTenantId"],
            await ErrorKeysAsync(await CopyAsync(
                client, target, new { sourceTenantId = target, activationReason = "contract" })));
        Assert.Equal(
            ["sourceTenantId"],
            await ErrorKeysAsync(await client.GetAsync(Url($"tenants/{target}/modules/copy-preview"), TestContext.Current.CancellationToken)));

        var unknown = Guid.CreateVersion7();
        await AssertProblemAsync(
            await CopyAsync(client, target, new { sourceTenantId = unknown, activationReason = "contract" }),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.copy_source_not_found");
        await AssertProblemAsync(
            await client.GetAsync(Url($"tenants/{target}/modules/copy-preview?sourceTenantId={unknown}"), TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.copy_source_not_found");
        await AssertProblemAsync(
            await CopyAsync(client, unknown, valid), HttpStatusCode.NotFound, "tenancy.tenant.not_found");
        await AssertProblemAsync(
            await client.GetAsync(Url($"tenants/{unknown}/modules/copy-preview?sourceTenantId={source}"), TestContext.Current.CancellationToken),
            HttpStatusCode.NotFound, "tenancy.tenant.not_found");

        // Hay que prender (pos) y apagar (messaging): cada motivo falta en su campo y el de la otra dirección se rechaza.
        await ChangeModulesAsync(client, source, "active", "contract", "pos");
        await ChangeModulesAsync(client, target, "active", "contract", "messaging");
        Assert.Equal(
            ["activationReason", "deactivationReason"],
            await ErrorKeysAsync(await CopyAsync(client, target, new { sourceTenantId = source })));
        await AssertProblemAsync(
            await CopyAsync(client, target, new { sourceTenantId = source, activationReason = "nonpayment", deactivationReason = "cancellation" }),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.reason_not_allowed");
        await AssertProblemAsync(
            await CopyAsync(client, target, new { sourceTenantId = source, activationReason = "contract", deactivationReason = "courtesy" }),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.reason_not_allowed");

        // GUID mal formado: lo responde el binder.
        using var malformed = new StringContent("""{"sourceTenantId":"abc","activationReason":"contract"}""", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(
            Url($"tenants/{target}/modules/copy"), malformed, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(
            Url($"tenants/{target}/modules/copy-preview?sourceTenantId=abc"), TestContext.Current.CancellationToken)).StatusCode);
    }

    private static HttpClient OperatorClient(QepApiFactory factory) =>
        StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, OperatorPermissionsOfTheConsole);

    private static string Url(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/{path}";

    private static Task<HttpResponseMessage> CopyAsync(HttpClient client, Guid target, object body) =>
        client.PostAsJsonAsync(Url($"tenants/{target}/modules/copy"), body, TestContext.Current.CancellationToken);

    private static async Task ChangeModulesAsync(
        HttpClient client, Guid tenantId, string status, string reason, params string[] keys)
    {
        var response = await client.PostAsJsonAsync(
            Url($"tenants/{tenantId}/modules/changes"),
            new { changes = keys.Select(key => new { key, status }).ToArray(), reason },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonElement> ReadOkAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url) =>
        await ReadOkAsync(await client.GetAsync(url, TestContext.Current.CancellationToken));

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()!).ToArray();

    private static async Task<string[]> ErrorKeysAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        return problem.GetProperty("errors").EnumerateObject().Select(property => property.Name)
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code) =>
        OperatorConsoleApiTests.AssertProblemAsync(response, status, code);
}
