using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Customers.Application;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

/// <summary>Spec 844: el filtro <c>tagIds</c> del listado de clientes contra la base.</summary>
public sealed class CustomerTagFilterApiTests
{
    private sealed record Arranged(HttpClient Client, CityFixture North, CityFixture South, Guid ClassificationId);

    private static HttpClient CreateTagger(QepApiFactory factory, string subjectId = SubjectId, string tenantId = TenantId) =>
        CreateClient(
            factory,
            subjectId,
            tenantId,
            CustomersPermissions.CustomerRead,
            CustomersPermissions.CustomerManage,
            CustomersPermissions.TagManage,
            CustomersPermissions.ClassificationRead,
            CustomersPermissions.ClassificationManage);

    private static async Task<Arranged> ArrangeAsync(QepApiFactory factory)
    {
        var client = CreateTagger(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client);
        return new Arranged(client, cities[0], cities[1], classification.Id);
    }

    private static Task<CustomerResponse> CreateAsync(Arranged arranged, string name, int number, CityFixture? city = null) =>
        CreateCustomerAsync(
            arranged.Client, (city ?? arranged.North).CityId, arranged.ClassificationId, name, $"900.000.{number:D3}-1");

    private static async Task<string[]> NamesAsync(HttpClient client, string query)
    {
        var page = await ListAsync(client, query);
        Assert.Equal(page.Items.Count, page.Total);
        return [.. page.Items.Select(item => item.Name).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task CustomersWithAnyOfTheTagsAreListedOnce()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;
        var first = await CreateTagAsync(client, "Mayorista");
        var second = await CreateTagAsync(client, "Feria");
        var onlyFirst = await CreateAsync(arranged, "Alfa", 1);
        var onlySecond = await CreateAsync(arranged, "Beta", 2);
        var both = await CreateAsync(arranged, "Gama", 3);
        await CreateAsync(arranged, "Delta", 4);
        await AssignTagsAsync(client, onlyFirst.Id, [first]);
        await AssignTagsAsync(client, onlySecond.Id, [second]);
        await AssignTagsAsync(client, both.Id, [first, second]);
        var query = $"?tagIds={first}&tagIds={second}";

        Assert.Equal(["Alfa", "Beta", "Gama"], await NamesAsync(client, query));
        var paged = await ListAsync(client, $"{query}&pageSize=2");
        Assert.Equal(2, paged.Items.Count);
        Assert.Equal(3, paged.Total);
    }

    [Fact]
    public async Task TagsNarrowTheOtherFilters()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;
        var tag = await CreateTagAsync(client, "Mayorista");
        var taggedNorth = await CreateAsync(arranged, "Alfa del Norte", 1);
        var taggedSouth = await CreateAsync(arranged, "Beta del Sur", 2, arranged.South);
        await CreateAsync(arranged, "Gama del Norte", 3);
        Guid taggedIncomplete;
        await using (var scope = lease.Factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<ICustomerWhatsAppDirectory>();
            taggedIncomplete = (await directory.EnsureAsync(
                Guid.Parse(TenantId),
                new WhatsAppContact("CO.1349120865530274", "+573001234567", "Laura Pérez", null),
                TestContext.Current.CancellationToken)).CustomerId;
        }

        foreach (var id in new[] { taggedNorth.Id, taggedSouth.Id, taggedIncomplete })
        {
            await AssignTagsAsync(client, id, [tag]);
        }

        Assert.Equal(["Alfa del Norte"], await NamesAsync(client, $"?tagIds={tag}&name=Norte"));
        Assert.Equal(["Alfa del Norte"], await NamesAsync(client, $"?tagIds={tag}&cityIds={arranged.North.CityId}"));
        Assert.Equal(["Alfa del Norte", "Beta del Sur"], await NamesAsync(client, $"?tagIds={tag}&isComplete=true"));
        Assert.Equal(["Laura Pérez"], await NamesAsync(client, $"?tagIds={tag}&isComplete=false"));
    }

    [Fact]
    public async Task ATaggedContactIsListedUnlessContactsAreExcluded()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;
        var tag = await CreateTagAsync(client, "Mayorista");
        var company = await CreateAsync(arranged, "Contacto Acme", 1);
        var contact = await CreateAsync(arranged, "Laura Pérez", 2);
        (await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{contact.Id}/company", new { companyId = company.Id }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        await AssignTagsAsync(client, contact.Id, [tag]);

        Assert.Equal(["Laura Pérez"], await NamesAsync(client, $"?tagIds={tag}"));
        Assert.Empty(await NamesAsync(client, $"?tagIds={tag}&contacts=exclude"));
    }

    [Fact]
    public async Task ADeletedOrForeignTagFindsNobody()
    {
        await using var lease = await RentAsync();
        var arranged = await ArrangeAsync(lease.Factory);
        using var client = arranged.Client;
        var deleted = await CreateTagAsync(client, "Temporal");
        var customer = await CreateAsync(arranged, "Alfa", 1);
        await AssignTagsAsync(client, customer.Id, [deleted]);
        (await client.DeleteAsync($"{CustomersUrl()}/tags/{deleted}", TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        using var stranger = CreateTagger(lease.Factory, OtherSubjectId, OtherTenantId);
        var classification = await CreateClassificationAsync(stranger, tenantId: OtherTenantId);
        var theirs = await CreateCustomerAsync(
            stranger, arranged.North.CityId, classification.Id, "Ajeno", "900.999.999-1", OtherTenantId);
        var foreign = await CreateTagAsync(stranger, "Ajena", OtherTenantId);
        await AssignTagsAsync(stranger, theirs.Id, [foreign], OtherTenantId);

        Assert.Empty(await NamesAsync(client, $"?tagIds={deleted}"));
        Assert.Empty(await NamesAsync(client, $"?tagIds={foreign}"));
    }
}
