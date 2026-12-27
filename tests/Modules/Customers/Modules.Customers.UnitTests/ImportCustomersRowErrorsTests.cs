using Modules.Customers.Domain;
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
}
