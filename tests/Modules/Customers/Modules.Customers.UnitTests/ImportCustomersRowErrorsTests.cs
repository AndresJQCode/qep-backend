using System.Reflection;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Tenancy.Domain;
using static Modules.Customers.UnitTests.CustomerWriteDoubles;
using static Modules.Customers.UnitTests.ImportCustomersTestBed;
using Bed = Modules.Customers.UnitTests.ImportCustomersTestBed;

namespace Modules.Customers.UnitTests;

/// <summary>Tarjeta 854: lo que el dominio rechaza sale como error de su fila y las demás se importan.</summary>
public sealed class ImportCustomersRowErrorsTests
{
    public enum Path
    {
        Creates,
        ByCuc,
        ByPhone,
    }

    [Theory]
    [InlineData("BusinessName", Path.Creates)]
    [InlineData("BusinessName", Path.ByCuc)]
    [InlineData("BusinessName", Path.ByPhone)]
    [InlineData("Email", Path.Creates)]
    [InlineData("Email", Path.ByCuc)]
    [InlineData("Email", Path.ByPhone)]
    public async Task AValueTheDomainRejectsIsARowErrorAndTheRestIsImported(string cell, Path path)
    {
        var customer = Stored("CLI08000001");
        var version = customer.Version;
        var bed = new Bed(Phones, customer);
        var row = path switch
        {
            Path.Creates => FullRow(2, "Caro", "4040") with { Phone = "3007777777" },
            Path.ByCuc => Row(2, "Otro", cuc: "CLI08000001"),
            _ => Row(2, "Otro"),
        };
        row = cell == "Email" ? row with { Email = "a@b" } : row with { BusinessName = new string('A', 161) };

        var response = await bed.ImportAsync(row, FullRow(3, "Beto", "3030") with { Phone = "3008888888" });

        Assert.Equal(
            cell == "Email" ? "customers.import.row.email_invalid" : "customers.import.row.business_name_too_long",
            ErrorOf(response, 2).Code);
        Assert.Equal(("Ana", version), (customer.Name, customer.Version));
        Assert.Equal("created", Assert.Single(response.Imported).Action);
        Assert.Equal("Beto", Assert.Single(bed.Repository.Added).Name);
    }

    [Theory]
    [InlineData(Path.ByCuc)]
    [InlineData(Path.ByPhone)]
    public async Task AForeignLegalEntityKeepsItsDocumentAndGetsTheTag(Path path)
    {
        var customer = Stored(
            "CLI00000001", "Tica", "+50688887777", "3101123456", IdentificationType.CedJur, country: "CR",
            personType: PersonType.Juridica);
        var bed = new Bed(Phones, customer);

        var response = await bed.ImportAsync(
            Row(2, "Tica", "+50688887777", cuc: path == Path.ByCuc ? "CLI00000001" : null, tags: "Nueva"));

        Assert.Empty(response.Errors);
        Assert.Equal("updated", Assert.Single(response.Imported).Action);
        Assert.Equal(
            (IdentificationType.CedJur, "3101123456", "CR", PersonType.Juridica),
            (customer.IdentificationType, customer.IdentificationNumber, customer.Country, customer.PersonType));
        Assert.Equal(["Nueva"], TagsOf(bed, customer));
    }

    [Fact]
    public async Task ADocumentTheCountryOfTheCustomerDoesNotAllowIsARowError()
    {
        var customer = Stored("CLI00000001", phone: "+34600111222", number: null, country: "ES");
        var bed = new Bed(Phones, customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", "+34600111222", type: "CC", number: "1010", cuc: "CLI00000001"),
            FullRow(3, "Beto", "3030") with { Phone = "3008888888" });

        var error = ErrorOf(response, 2);
        Assert.Equal(("customers.import.row.identification_type_invalid", "IdentificationType"), (error.Code, error.Field));
        Assert.Equal("created", Assert.Single(response.Imported).Action);
        Assert.Null(customer.IdentificationNumber);
    }

    [Fact]
    public async Task ACostaRicanLegalEntityWithAPassportIsARowError()
    {
        var customer = Stored(
            "CLI00000001", "Tica", "+50688887777", "3101123456", IdentificationType.CedJur, country: "CR",
            personType: PersonType.Juridica);
        var bed = new Bed(Phones, customer);

        var response = await bed.ImportAsync(
            Row(2, "Tica", "+50688887777", type: "PASAPORTE", number: "AB123", cuc: "CLI00000001"));

        Assert.Equal("customers.import.row.person_type_requires_ced_jur", ErrorOf(response, 2).Code);
        Assert.Equal((IdentificationType.CedJur, "3101123456"), (customer.IdentificationType, customer.IdentificationNumber));
    }

    [Fact]
    public async Task ANaturalPersonWithAStoredLegalEntityDocumentIsARowError()
    {
        var customer = Stored(
            "CLI00000001", "Ana", "+50688887777", "101110111", IdentificationType.CedFis, country: "CR",
            personType: PersonType.Natural);
        // Un par que la regla de hoy no deja escribir: sólo puede venir de antes de ella.
        typeof(Customer).GetProperty(nameof(Customer.IdentificationType), BindingFlags.Public | BindingFlags.Instance)!
            .SetValue(customer, IdentificationType.CedJur);
        var bed = new Bed(Phones, customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", "+50688887777", cuc: "CLI00000001"),
            FullRow(3, "Beto", "3030") with { Phone = "3008888888" });

        var error = ErrorOf(response, 2);
        Assert.Equal(("customers.import.row.ced_jur_requires_juridica", "IdentificationType"), (error.Code, error.Field));
        Assert.Equal("created", Assert.Single(response.Imported).Action);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANameTooLongForTheFirstAddressIsARowError(bool completesAnIncomplete)
    {
        var incomplete = Incomplete();
        var bed = completesAnIncomplete ? new Bed(Phones, incomplete) : new Bed(Phones);

        var response = await bed.ImportAsync(
            FullRow(2, new string('a', 121), "4040") with { Phone = "3001234567", Address = "Calle 2" },
            FullRow(3, "Beto", "3030") with { Phone = "3008888888", Address = "Calle 3" });

        var error = ErrorOf(response, 2);
        Assert.Equal(("customers.import.row.name_too_long", "Name"), (error.Code, error.Field));
        Assert.Equal(3, Assert.Single(response.Imported).RowNumber);
        Assert.False(incomplete.IsComplete);
    }

    // Guarda contra pasarse: el tope de 120 es sólo de la primera dirección.
    [Theory]
    [InlineData("creates_without_address")]
    [InlineData("updates_with_cuc")]
    [InlineData("second_row_of_the_completed")]
    public async Task ALongNameWithoutAFirstAddressIsImported(string scenario)
    {
        var longName = new string('a', 160);
        var customer = scenario == "second_row_of_the_completed" ? Incomplete() : Stored("CLI08000001");
        var bed = new Bed(Phones, customer)
        {
            Tenants = TenantDirectory.WithPolicy(new(new FieldRequirement(false, true), new FieldRequirement(true, true))),
        };
        var long2 = Row(2, longName, "3009999999", department: "Atlantico", city: "Barranquilla");
        ExcelCustomerRow[] rows = scenario switch
        {
            "creates_without_address" => [long2],
            "updates_with_cuc" => [long2 with { Cuc = "CLI08000001", Address = "Calle 2" }],
            _ =>
            [
                Row(2, "Laura", address: "Calle 2", department: "Atlantico", city: "Barranquilla"),
                Row(3, longName, address: "Calle 3", department: "Atlantico", city: "Barranquilla"),
            ],
        };

        var response = await bed.ImportAsync(rows);

        Assert.Empty(response.Errors);
        Assert.Equal(rows.Length, response.ImportedCount);
    }

    // Como lo deja el primer mensaje de WhatsApp: nombre, teléfono y BSUID.
    private static Customer Incomplete() =>
        Customer.CreateIncomplete(
            CustomerId.New(), CustomerWriteDoubles.Tenant, "Laura", "+573001234567", "CO", "CO.1349120865530274",
            CustomerWriteDoubles.Now, Phones);

    // Guarda de hoy: una jurídica que la fila muda a Colombia sigue necesitando su NIT.
    [Fact]
    public async Task AForeignLegalEntityMovedToColombiaWithoutANitStillNeedsIt()
    {
        var customer = Stored(
            "CLI00000001", "Iberica", "+34600111222", "B1234567", IdentificationType.Nif, country: "ES",
            personType: PersonType.Juridica);
        var bed = new Bed(Phones, customer);

        var response = await bed.ImportAsync(Row(
            2, "Iberica", "3001234567", cuc: "CLI00000001", department: "Atlantico", city: "Barranquilla"));

        Assert.Equal("customers.import.row.person_type_requires_nit", ErrorOf(response, 2).Code);
        Assert.Equal("ES", customer.Country);
    }
}
