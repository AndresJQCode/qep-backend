using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Customers.Application;
using Npgsql;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// Spec 901 §3.1: los caminos de Customers que cambian los datos tributarios de un cliente dejan
/// <c>customers.customer.tax-data-changed.v1</c> en el outbox de plataforma, y los demás no dejan nada.
/// </summary>
public sealed class CustomerTaxDataChangedEventTests
{
    private const string EventName = "customers.customer.tax-data-changed.v1";

    private static Dictionary<string, object?> Body(
        Guid cityId, Guid classificationId, bool vatSurplus = false, string phone = "310 935 2187") => new()
        {
            ["name"] = "Verde Esencial S.A.S.",
            ["identificationType"] = "NIT",
            ["identificationNumber"] = "900.123.456-1",
            ["phone"] = phone,
            ["email"] = "compras@verde.co",
            ["address"] = "Calle 10 # 45-12",
            ["country"] = "CO",
            ["cityId"] = cityId,
            ["classificationId"] = classificationId,
            ["vatSurplus"] = vatSurplus
        };

    private sealed record Arranged(HttpClient Client, CityFixture City, Guid ClassificationId, CustomerResponse Customer);

    private static async Task<Arranged> ArrangeAsync(QepApiFactory factory)
    {
        var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var customer = await CreateCustomerAsync(client, city.CityId, classification.Id);
        return new Arranged(client, city, classification.Id, customer);
    }

    private static async Task<long> PublishedAsync(string connectionString, Guid customerId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = @event AND payload->>'customerId' = @customer",
            connection);
        command.Parameters.AddWithValue("event", EventName);
        command.Parameters.AddWithValue("customer", customerId.ToString());
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task PutAsync(HttpClient client, Guid customerId, object body)
    {
        using var response = await PutCustomerAsync(client, customerId, body);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
    }

    private static async Task ImportAsync(HttpClient client, params ExcelRowInput[] rows)
    {
        using var upload = BuildExcelUpload("clientes.xlsx", rows);
        var response = await client.PostAsync($"{CustomersUrl()}/import", upload, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{(int)response.StatusCode} {text}");
        var result = JsonSerializer.Deserialize<ImportCustomersResponse>(text, JsonSerializerOptions.Web)!;
        Assert.Empty(result.Errors);
        Assert.Equal(rows.Length, result.ImportedCount);
    }

    [Fact]
    public async Task UpdatingTheVatSurplusPublishesTheEvent()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;

        await PutAsync(client, arranged.Customer.Id, Body(arranged.City.CityId, arranged.ClassificationId, vatSurplus: true));

        Assert.Equal(1, await PublishedAsync(lease.Database.GetConnectionString(), arranged.Customer.Id));
    }

    [Fact]
    public async Task UpdatingOnlyThePhonePublishesNothing()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;

        await PutAsync(client, arranged.Customer.Id, Body(arranged.City.CityId, arranged.ClassificationId, phone: "320 000 0000"));

        Assert.Equal(0, await PublishedAsync(lease.Database.GetConnectionString(), arranged.Customer.Id));
    }

    [Fact]
    public async Task UpdatingTheAgentCitiesPublishesTheEvent()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;
        var body = Body(arranged.City.CityId, arranged.ClassificationId);
        body["withholdingAgentCities"] = new[] { new { type = "ReteICA", country = "CO", cityId = arranged.City.CityId } };

        await PutAsync(client, arranged.Customer.Id, body);

        Assert.Equal(1, await PublishedAsync(lease.Database.GetConnectionString(), arranged.Customer.Id));
    }

    [Fact]
    public async Task CompletingAnIncompleteCustomerWithSurplusPublishesTheEvent()
    {
        await using var lease = await RentAsync();
        using var client = CreateManager(lease.Factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var incomplete = await SeedIncompleteAsync(lease.Factory);

        await PutAsync(client, incomplete, Body(city.CityId, classification.Id, vatSurplus: true));

        Assert.Equal(1, await PublishedAsync(lease.Database.GetConnectionString(), incomplete));
    }

    [Fact]
    public async Task ARejectedUpdatePublishesNothing()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{CustomersUrl()}/{arranged.Customer.Id}")
        {
            Content = JsonContent.Create(Body(arranged.City.CityId, arranged.ClassificationId, vatSurplus: true))
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{arranged.Customer.Version + 1}\"");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal(0, await PublishedAsync(lease.Database.GetConnectionString(), arranged.Customer.Id));
    }

    [Fact]
    public async Task ImportingAChangedSurplusPublishesOnlyForTheChangedCustomers()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var manager = arranged.Client;
        using var importer = CreateImporter(lease.Factory);
        var other = await CreateCustomerAsync(
            manager, arranged.City.CityId, arranged.ClassificationId, "Otro S.A.S.", "900.999.999-9");

        ExcelRowInput Row(CustomerResponse customer, string vatSurplus) => new(
            Cuc: customer.Cuc, Name: customer.Name, IdentificationNumber: customer.IdentificationNumber,
            Phone: customer.Phone, Department: arranged.City.DepartmentName, City: arranged.City.CityName,
            Classification: "Mediano", VatSurplus: vatSurplus);

        await ImportAsync(importer, Row(arranged.Customer, "Si"), Row(other, "No"));

        var connectionString = lease.Database.GetConnectionString();
        Assert.Equal(1, await PublishedAsync(connectionString, arranged.Customer.Id));
        Assert.Equal(0, await PublishedAsync(connectionString, other.Id));
    }

    [Fact]
    public async Task ImportingAChangedRetefuentePublishesTheEvent()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var manager = arranged.Client;
        using var importer = CreateImporter(lease.Factory);
        var connectionString = lease.Database.GetConnectionString();
        await InsertTaxRateAsync(connectionString, "Retefuente servicios", "Retefuente", 4m);
        var customer = arranged.Customer;

        await ImportAsync(importer, new ExcelRowInput(
            Cuc: customer.Cuc, Name: customer.Name, IdentificationNumber: customer.IdentificationNumber,
            Phone: customer.Phone, Department: arranged.City.DepartmentName, City: arranged.City.CityName,
            Classification: "Mediano", Retefuente: "Retefuente servicios"));

        Assert.Equal(1, await PublishedAsync(connectionString, customer.Id));
    }

    [Fact]
    public async Task MergingPublishesForTheSurvivor()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var manager = arranged.Client;
        var merged = await CreateCustomerAsync(
            manager, arranged.City.CityId, arranged.ClassificationId, "Otro S.A.S.", "900.999.999-9");
        using var merger = CreateClient(
            lease.Factory, SubjectId, TenantId,
            CustomersPermissions.CustomerRead, CustomersPermissions.CustomerManage, CustomersPermissions.CustomerMerge);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{CustomersUrl()}/{arranged.Customer.Id}/merge")
        {
            Content = JsonContent.Create(new { mergedCustomerIds = new[] { merged.Id } })
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{arranged.Customer.Version}\"");

        var response = await merger.SendAsync(request, TestContext.Current.CancellationToken);

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        var connectionString = lease.Database.GetConnectionString();
        Assert.Equal(1, await PublishedAsync(connectionString, arranged.Customer.Id));
        Assert.Equal(0, await PublishedAsync(connectionString, merged.Id));
    }

    [Fact]
    public async Task ChangingABillingProfilePublishesNothing()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;
        var connectionString = lease.Database.GetConnectionString();
        var rate = await InsertTaxRateAsync(connectionString, "Retefuente servicios", "Retefuente", 4m);
        var profile = new Dictionary<string, object?>
        {
            ["name"] = "Comercial Andina SAS",
            ["personType"] = "Juridica",
            ["identificationType"] = "NIT",
            ["identificationNumber"] = "900123456",
            ["phone"] = "3001234567",
            ["email"] = "facturas@andina.co",
            ["address"] = "Cra 43A # 1-50",
            ["country"] = "CO",
            ["cityId"] = arranged.City.CityId,
            ["withholdingTaxRateIds"] = new[] { rate },
            ["vatSurplus"] = true,
            ["isPrincipal"] = false
        };

        var response = await client.PostAsJsonAsync(
            $"{CustomersUrl()}/{arranged.Customer.Id}/billing-profiles", profile, TestContext.Current.CancellationToken);

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        Assert.Equal(0, await PublishedAsync(connectionString, arranged.Customer.Id));
    }
}
