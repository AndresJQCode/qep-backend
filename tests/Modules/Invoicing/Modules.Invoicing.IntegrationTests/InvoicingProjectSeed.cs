using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Modules.Customers.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Siigo.Application;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;
using static Modules.Invoicing.IntegrationTests.InvoicingApiHarness;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>Un proyecto en blanco con un cobro por horas confirmado (la mesa 16 de la tarjeta 724) y lo que su factura necesita.</summary>
internal sealed record ProjectChargeSeed(
    Guid ProjectId, Guid ChargeId, Guid CustomerId, Guid DevelopmentVariant, Guid TrainingVariant, Guid RetentionRate, CompanyAccount Company);

/// <summary>Qué deja sin cumplir la siembra, para las pruebas de lo que falta.</summary>
internal sealed record ProjectChargeSeedOptions(bool PreInvoiceRequired = false, bool PurchaseOrderRequired = true, bool WithPurchaseOrder = true);

/// <summary>Por las APIs de catálogo y clientes, y por los repositorios y el dominio de Proyectos: el cobro queda confirmado con sus líneas y su
/// anticipo descontado, sin SQL (un proyecto en blanco no tiene anticipo propio, y aquí sólo importa lo congelado).</summary>
internal static class InvoicingProjectSeed
{
    private static readonly string[] CatalogAndCustomerPermissions =
    [
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
        CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage,
        CompaniesPermissions.CompanyRead,
        CustomersPermissions.CustomerRead,
        CustomersPermissions.CustomerManage,
        CustomersPermissions.ClassificationRead,
        CustomersPermissions.ClassificationManage,
    ];

    public static async Task<ProjectChargeSeed> SeedProjectChargeAsync(
        this InvoicingWorld world, ProjectChargeSeedOptions? options = null)
    {
        options ??= new ProjectChargeSeedOptions();
        var ct = TestContext.Current.CancellationToken;
        foreach (var module in new[] { "quotations", "orders", "projects" })
        {
            await ExecuteAsync(
                world.ConnectionString,
                """
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES (@tenantId, @module, now(), 'manual')
                ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
                """,
                ("tenantId", world.TenantId),
                ("module", module));
        }

        using var client = world.ClientWith(CatalogAndCustomerPermissions);
        var route = $"/api/v1/tenants/{world.TenantId}";
        var company = await ReadAsync(await client.GetAsync($"{route}/companies/{world.CafeCompany}", ct));
        var bank = company.GetProperty("bankAccounts")[0];
        var account = new CompanyAccount(
            world.CafeCompany, bank.GetProperty("bankName").GetString()!, bank.GetProperty("accountNumber").GetString()!);

        var vat = await ReadAsync(await client.PostAsJsonAsync($"{route}/catalog/tax-rates", new { name = "IVA 19%", percentage = 19m }, ct));
        var retention = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/catalog/tax-rates", new { name = "ReteFuente", percentage = 11m, type = "Retefuente" }, ct));
        var retentionId = retention.GetProperty("id").GetGuid();
        var development = await CreateServiceAsync(client, route, "Desarrollo a la medida", "SRV-DEV", vat.GetProperty("id").GetGuid());
        var training = await CreateServiceAsync(client, route, "Capacitación", "SRV-CAP", taxRateId: null);

        var classification = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/customers/classifications", new { name = "Mediano", prefix = "MED" }, ct));
        var customer = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/customers",
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.555.444-1",
                phone = "310 935 2187",
                email = "compras@verde.example.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                personType = "Juridica",
                cityId = await AnyCityIdAsync(client),
                classificationId = classification.GetProperty("id").GetGuid(),
                withRetention = true,
                vatSurplus = false,
                withholdingTaxRateIds = new[] { retentionId },
            },
            ct));
        var customerId = customer.GetProperty("id").GetGuid();

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var now = DateTimeOffset.UtcNow;
        var responsible = await services.GetRequiredService<IMembershipDirectory>()
            .FindActiveMembershipIdAsync(world.OwnerUserId, world.TenantId, ct)
            ?? throw new InvalidOperationException("The owner has no active membership.");

        var types = services.GetRequiredService<IServiceTypeRepository>();
        var developmentType = ServiceType.Create(
            world.TenantId, "Desarrollo", new ServiceVariantSnapshot(development.Variant, development.Product, "Desarrollo a la medida", "SRV-DEV"), now);
        var trainingType = ServiceType.Create(
            world.TenantId, "Capacitación", new ServiceVariantSnapshot(training.Variant, training.Product, "Capacitación", "SRV-CAP"), now);
        types.Add(developmentType);
        types.Add(trainingType);

        var project = Project.CreateBlank(world.TenantId, "Portal de clientes", responsible, customerId, "Verde Esencial S.A.S.", now);
        project.PullActivity();
        services.GetRequiredService<IProjectRepository>().Add(project);
        var unitOfWork = services.GetRequiredService<IProjectsUnitOfWork>();
        await unitOfWork.SaveChangesAsync(ct);

        var settings = ProjectBillingSettings.Create(world.TenantId, project.Id, now);
        settings.ChangeBilling(
            new ProjectBillingChange(
                null, world.CafeCompany, new ProjectBillingAccount(account.BankName, account.AccountNumber, "COP"),
                options.PreInvoiceRequired, options.PurchaseOrderRequired),
            null, DateOnly.FromDateTime(now.UtcDateTime), now);
        services.GetRequiredService<IProjectBillingSettingsRepository>().Add(settings);

        var charge = ProjectCharge.StartDraft(
            world.TenantId, project.Id, 1, "Horas trabajadas", "COP", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), responsible, now);
        var lines = charge.Confirm(
            new ProjectChargeDraft(
                [Hour(developmentType.Id, "Desarrollo", 19, 480_000m), Hour(trainingType.Id, "Capacitación", 0, 5_280_000m)],
                [], [], [],
                new ProjectChargeAmounts(1_760_000m, 146_666.67m, 1_613_333.33m, 27_866.67m),
                4_000_000m),
            new ProjectChargeIssuer(world.CafeCompany, "Café La Montaña SAS", true),
            Guid.CreateVersion7(),
            now);
        if (options.WithPurchaseOrder)
        {
            var order = ClientPurchaseOrder.Create(
                world.TenantId, project.Id,
                new ClientPurchaseOrderData("OC-2026-311", new DateOnly(2026, 12, 1), null, "COP", null, Guid.CreateVersion7(), "oc.pdf", []),
                now);
            services.GetRequiredService<IClientPurchaseOrderRepository>().Add(order);
            charge.SetPurchaseOrder(order.Id, currentInForce: false, now);
        }

        var charges = services.GetRequiredService<IProjectChargeRepository>();
        charges.Add(charge);
        charges.AddLines(lines);
        await unitOfWork.SaveChangesAsync(ct);

        return new ProjectChargeSeed(project.Id, charge.Id, customerId, development.Variant, training.Variant, retentionId, account);
    }

    /// <summary>La conexión configurada para ese cobro. <c>send_to_dian</c> queda apagado.</summary>
    public static async Task ConfigureSiigoForChargeAsync(
        this InvoicingWorld world, ProjectChargeSeed seed, bool linkTraining = true)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var settings = await services.GetRequiredService<ISiigoSettingsRepository>()
            .FindOrCreateAsync(world.TenantId, world.MainConnection, withVariantLinks: true, ct)
            ?? throw new InvalidOperationException("The settings of the connection were not created.");
        settings.UpdateDocument(new SiigoDocumentSettings("24446", "11", "3", false, false, false, "FLETE"));
        settings.ReplaceTaxLinks([new SiigoTaxLink(19, "13156")]);
        settings.ReplaceWithholdingLinks([new SiigoWithholdingLink(seed.RetentionRate, "13158")]);
        settings.UpdatePayments(new SiigoPaymentSettings(
            [new SiigoPaymentLink(BankAccountKey.Normalize(seed.Company.BankName, seed.Company.AccountNumber)!, "5101")],
            CreditPaymentTypeId: "5102",
            CreditDays: 30,
            CashOnDeliveryPaymentTypeId: "5103",
            DefaultPaymentTypeId: "5101"));
        var seller = await services.GetRequiredService<IMembershipDirectory>()
            .FindActiveMembershipIdAsync(world.OwnerUserId, world.TenantId, ct)
            ?? throw new InvalidOperationException("The owner has no active membership.");
        settings.ReplaceSellerLinks([new SiigoSellerLink(seller, "629", "ANA GOMEZ")]);
        var at = DateTimeOffset.UtcNow;
        settings.LinkVariant(
            seed.DevelopmentVariant, "SRV-DEV", "p-1", "Desarrollo a la medida", SiigoLinkOrigin.Manual, world.OwnerUserId, at);
        if (linkTraining)
        {
            settings.LinkVariant(seed.TrainingVariant, "SRV-CAP", "p-2", "Capacitación", SiigoLinkOrigin.Manual, world.OwnerUserId, at);
        }

        await services.GetRequiredService<ISiigoUnitOfWork>().SaveChangesAsync(ct);
    }

    private static ChargeDraftLine Hour(Guid serviceTypeId, string name, int tax, decimal value) =>
        new(
            new ClaimedHour(
                Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Talleres", null, Guid.CreateVersion7(), new DateOnly(2026, 12, 10), 60,
                serviceTypeId),
            Guid.CreateVersion7(),
            "Desarrollo",
            value,
            ProjectRateSource.Settings,
            new ChargeServiceType(serviceTypeId, name, tax),
            tax,
            value,
            Late: false,
            Included: true);

    private static async Task<(Guid Product, Guid Variant)> CreateServiceAsync(
        HttpClient client, string route, string name, string code, Guid? taxRateId)
    {
        var product = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/catalog/products",
            new
            {
                name,
                kind = "Service",
                salesUnit = "Hour",
                taxRateId,
                variants = new[]
                {
                    new
                    {
                        code,
                        pricing = new
                        {
                            prices = new Dictionary<string, decimal> { ["COP"] = 100_000m },
                            scales = new object[] { new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 } },
                            packagingUnits = Array.Empty<int>(),
                        },
                    },
                },
            },
            TestContext.Current.CancellationToken));
        return (product.GetProperty("id").GetGuid(), product.GetProperty("variants")[0].GetProperty("id").GetGuid());
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }
}
