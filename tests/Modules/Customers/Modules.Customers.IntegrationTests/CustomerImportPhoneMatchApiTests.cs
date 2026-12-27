using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Qep.Testing;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

/// <summary>Tarjeta 846: la importación reconoce por su teléfono al cliente que ya existe. Aquí va lo que las unitarias no ven:
/// la consulta contra Postgres y la importación por HTTP.</summary>
public sealed class CustomerImportPhoneMatchApiTests
{
    private const string Phone = "+573001234567";

    [Fact]
    public async Task OnlyActiveUnmergedCustomersOfTheTenantOwnAPhone()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var connectionString = lease.Database.GetConnectionString();
        using var mine = CreateManager(factory);
        using var theirs = CreateClient(
            factory,
            OtherSubjectId,
            OtherTenantId,
            CustomersPermissions.CustomerManage,
            CustomersPermissions.ClassificationManage);
        var city = await EnsureCityAsync(mine);
        var classification = await CreateClassificationAsync(mine);
        var theirCity = await EnsureCityAsync(theirs);
        var theirClassification = await CreateClassificationAsync(theirs, "Mediano", "CLI", OtherTenantId);
        var first = await CreateWithPhoneAsync(mine, city.CityId, classification.Id, "Primero", "900.111.111-1");
        var second = await CreateWithPhoneAsync(mine, city.CityId, classification.Id, "Segundo", "900.222.222-2");
        var inactive = await CreateWithPhoneAsync(mine, city.CityId, classification.Id, "Inactivo", "900.333.333-3");
        var merged = await CreateWithPhoneAsync(mine, city.CityId, classification.Id, "Fusionado", "900.444.444-4");
        await CreateWithPhoneAsync(
            theirs, theirCity.CityId, theirClassification.Id, "Ajeno", "900.555.555-5", OtherTenantId);
        await MarkMergedAsync(connectionString, merged.Id, first.Id);
        // El fusionado vuelve a is_active = true para que lo descarte el filtro de fusionados y no el de activos.
        await ExecuteAsync(connectionString, "UPDATE customers.customers SET is_active = true WHERE id = @id", merged.Id);
        await ExecuteAsync(connectionString, "UPDATE customers.customers SET is_active = false WHERE id = @id", inactive.Id);

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        var owners = await repository.FindActiveOwnersByPhoneE164Async(
            Guid.Parse(TenantId), [Phone, "+573009999999"], TestContext.Current.CancellationToken);
        var none = await repository.FindActiveOwnersByPhoneE164Async(
            Guid.Parse(TenantId), [], TestContext.Current.CancellationToken);

        var match = Assert.Single(owners);
        Assert.Equal(Phone, match.Key);
        Assert.Equal(
            [
                new CustomerPhoneOwner(new CustomerId(first.Id), IdentificationType.Nit, "900.111.111-1"),
                new CustomerPhoneOwner(new CustomerId(second.Id), IdentificationType.Nit, "900.222.222-2"),
            ],
            match.Value.OrderBy(owner => owner.IdentificationNumber, StringComparer.Ordinal));
        Assert.Empty(none);
    }

    private static async Task<CustomerResponse> CreateWithPhoneAsync(
        HttpClient client, Guid cityId, Guid classificationId, string name, string number, string tenantId = TenantId)
    {
        var response = await client.PostAsJsonAsync(
            CustomersUrl(tenantId),
            NewCustomerBody(cityId, classificationId, name: name, identificationNumber: number, phone: "300 123 4567"),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return customer;
    }

    private static async Task ExecuteAsync(string connectionString, string sql, Guid id)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }
}
