using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Tenancy.Domain;
using static Modules.Customers.UnitTests.CustomerWriteDoubles;
using static Modules.Customers.UnitTests.ImportCustomersTestBed;
using Bed = Modules.Customers.UnitTests.ImportCustomersTestBed;

namespace Modules.Customers.UnitTests;

/// <summary>Tarjeta 846: una fila sin CUC que coincide por teléfono con un cliente. Con el normalizador real: los formatos y
/// los países de un teléfono son parte de lo que se prueba. La política es la de siempre (documento y ciudad obligatorios al
/// crear), salvo donde la prueba dice otra cosa.</summary>
public sealed class ImportCustomersPhoneMatchTests
{
    private static readonly Guid RateA = Guid.Parse("01900000-0000-7000-8000-00000000a001");
    private static readonly Guid RateB = Guid.Parse("01900000-0000-7000-8000-00000000a002");

    private static Bed NewBed(params Customer[] existing) => new(Phones, existing)
    {
        TaxRates = new CustomerWriteDoubles.TaxRates(Rate(RateA, "Compras"), Rate(RateB, "Servicios")),
    };

    private static CustomerTaxRateRef Rate(Guid id, string name) =>
        new(id, name, CustomerImportColumns.Retefuente, Customer.ColombiaCountryCode, 2.5m, IsActive: true, Withholds: true);

    [Fact]
    public async Task ARowWithNamePhoneAndTagUpdatesTheCustomerWithThatPhone()
    {
        var customer = Stored("CLI08000001");
        var bed = NewBed(customer);
        SeedTag(bed, customer, "Anterior");

        var response = await bed.ImportAsync(Row(2, "Ana Maria", "+57 300 123 4567", tags: "Nueva"));

        Assert.Empty(response.Errors);
        Assert.Empty(bed.Repository.Added);
        Assert.Equal(new ImportedCustomerRow(2, "CLI08000001", "Ana Maria", "updated", false), Assert.Single(response.Imported));
        Assert.Equal("Ana Maria", customer.Name);
        Assert.Equal((IdentificationType.Cc, "1010"), (customer.IdentificationType, customer.IdentificationNumber));
        Assert.Equal("Calle 1", customer.Address);
        Assert.Equal(CustomerWriteDoubles.CityId, customer.CityId);
        Assert.Equal(["Anterior", "Nueva"], TagsOf(bed, customer));
    }

    [Fact]
    public async Task BlankCellsOfARowMatchedByPhoneKeepWhatTheCustomerHas()
    {
        var customer = Stored("CLI08000001", email: "ana@verde.co", businessName: "Ana SAS", vatSurplus: true);
        customer.SetWithholdingTaxRates([RateA], CustomerWriteDoubles.Now);
        var bed = NewBed(customer);

        var blank = await bed.ImportAsync(Row(2, email: " ", vatSurplus: " "));

        Assert.Empty(blank.Errors);
        Assert.Equal("ana@verde.co", customer.Email);
        Assert.Equal("Ana SAS", customer.BusinessName);
        Assert.True(customer.VatSurplus);
        Assert.Equal([RateA], customer.WithholdingTaxRateIds);

        var written = await bed.ImportAsync(
            Row(2, email: "nuevo@verde.co", businessName: "Otra SAS", vatSurplus: "No", retefuente: "Servicios"));

        Assert.Empty(written.Errors);
        Assert.Equal("nuevo@verde.co", customer.Email);
        Assert.Equal("Otra SAS", customer.BusinessName);
        Assert.False(customer.VatSurplus);
        Assert.Equal([RateB], customer.WithholdingTaxRateIds);
    }

    // Guarda de lo que ya hace una fila con CUC: la tarjeta 846 no la cambia.
    [Fact]
    public async Task BlankCellsOfARowWithACucStillClear()
    {
        var customer = Stored("CLI08000001", email: "ana@verde.co", businessName: "Ana SAS", vatSurplus: true);
        customer.SetWithholdingTaxRates([RateA], CustomerWriteDoubles.Now);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(Row(2, cuc: "CLI08000001"));

        Assert.Empty(response.Errors);
        Assert.Null(customer.Email);
        Assert.Null(customer.BusinessName);
        Assert.False(customer.VatSurplus);
        Assert.Empty(customer.WithholdingTaxRateIds);
    }

    [Fact]
    public async Task APhoneOfTwoCustomersIsARowErrorAndTheRestIsImported()
    {
        var first = Stored("CLI08000001", "Primero");
        var second = Stored("CLI08000002", "Segundo", number: "2020");
        var bed = NewBed(first, second);

        var response = await bed.ImportAsync(
            Row(2, "Ana", tags: "Nueva"),
            Row(3, "Beto", "3009999999", "CC", "3030", department: "Atlantico", city: "Barranquilla"));

        var error = ErrorOf(response, 2);
        Assert.Equal("customers.import.row.phone_ambiguous", error.Code);
        Assert.Equal("Phone", error.Field);
        Assert.Equal("3001234567", error.RowData!.Phone);
        Assert.Equal("created", Assert.Single(response.Imported).Action);
        Assert.Equal("Primero", first.Name);
        Assert.Equal("Segundo", second.Name);
        Assert.Empty(bed.Tags.Assignments);
    }

    [Fact]
    public async Task ADifferentDocumentCreatesAnotherCustomer()
    {
        var customer = Stored("CLI08000001");
        var version = customer.Version;
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Beto", type: "CC", number: "2020", department: "Atlantico", city: "Barranquilla"));

        Assert.Empty(response.Errors);
        Assert.Equal("created", Assert.Single(response.Imported).Action);
        Assert.Equal("Beto", Assert.Single(bed.Repository.Added).Name);
        Assert.Equal(("Ana", "1010", version), (customer.Name, customer.IdentificationNumber, customer.Version));
    }

    [Fact]
    public async Task ADifferentDocumentOwnedByAThirdCustomerIsTaken()
    {
        var bed = NewBed(Stored("CLI08000001"), Stored("CLI08000002", "Tercero", "3009999999", "2020"));

        var response = await bed.ImportAsync(
            Row(2, "Beto", type: "CC", number: "2020", department: "Atlantico", city: "Barranquilla"));

        Assert.Equal("customers.import.row.identification_taken", ErrorOf(response, 2).Code);
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ADocumentOwnedByAnotherCustomerIsTakenEvenIfThePhoneMatches()
    {
        var withoutDocument = Stored("CLI08000001", number: null);
        var bed = NewBed(withoutDocument, Stored("CLI08000002", "Tercero", "3009999999", "2020"));

        var response = await bed.ImportAsync(Row(2, "Ana Maria", type: "CC", number: "2020", tags: "Nueva"));

        Assert.Equal("customers.import.row.identification_taken", ErrorOf(response, 2).Code);
        Assert.Equal("Ana", withoutDocument.Name);
        Assert.Empty(bed.Tags.Assignments);
    }

    [Fact]
    public async Task ANewRowWithoutRequiredDataKeepsItsErrors()
    {
        var bed = NewBed(Stored("CLI08000001"));

        var response = await bed.ImportAsync(Row(2, "Beto", "3009999999"));

        Assert.Equal(
            [
                "customers.import.row.city_required",
                "customers.import.row.department_required",
                "customers.import.row.identification_number_required",
                "customers.import.row.identification_type_required",
            ],
            response.Errors.Select(error => error.Code).Order(StringComparer.Ordinal));
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task EachPhoneOfTheFileUpdatesItsOwnCustomer()
    {
        var ana = Stored("CLI08000001", "Ana");
        var beto = Stored("CLI08000002", "Beto", "3009999999", "2020");
        var caro = Stored("CLI08000003", "Caro", "3008888888", "3030");
        var bed = NewBed(ana, beto, caro);

        var response = await bed.ImportAsync(
            Row(2, "Caro Dos", "3008888888"), Row(3, "Ana Dos"), Row(4, "Beto Dos", "300 999 9999"));

        Assert.Empty(response.Errors);
        Assert.Empty(bed.Repository.Added);
        Assert.Equal(("Ana Dos", "Beto Dos", "Caro Dos"), (ana.Name, beto.Name, caro.Name));
        Assert.Equal(["CLI08000003", "CLI08000001", "CLI08000002"], response.Imported.Select(row => row.Cuc));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("CLI08000001")]
    public async Task TwoRowsWithTheSamePhoneUpdateTheSameCustomerInOrder(string? cucOfTheFirst)
    {
        var customer = Stored("CLI08000001");
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Primera", cuc: cucOfTheFirst, tags: "VIP"),
            Row(3, "Segunda", tags: "VIP"));

        Assert.Empty(response.Errors);
        Assert.Equal(["updated", "updated"], response.Imported.Select(row => row.Action));
        Assert.Empty(bed.Repository.Added);
        Assert.Equal("Segunda", customer.Name);
        Assert.Equal(["Vip"], TagsOf(bed, customer));
    }

    // Guarda de hoy: sin cliente previo, dos filas nuevas con el mismo teléfono siguen siendo dos.
    [Fact]
    public async Task TwoNewRowsWithTheSamePhoneCreateTwoCustomers()
    {
        var bed = NewBed();

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010", department: "Atlantico", city: "Barranquilla"),
            Row(3, "Beto", type: "CC", number: "2020", department: "Atlantico", city: "Barranquilla"));

        Assert.Empty(response.Errors);
        Assert.Equal(["Ana", "Beto"], bed.Repository.Added.Select(customer => customer.Name));
    }

    [Fact]
    public async Task AForeignCustomerKeepsItsNumber()
    {
        var customer = Stored("CLI00000001", phone: "+573001234567", number: null, country: "ES");
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(Row(2, phone: "3001234567"));

        Assert.Empty(response.Errors);
        Assert.Equal("updated", Assert.Single(response.Imported).Action);
        Assert.Equal("+573001234567", customer.PhoneE164);
        Assert.Equal("ES", customer.Country);
    }

    [Fact]
    public async Task ADocumentTheCountryDoesNotAllowIsARowError()
    {
        var foreign = Stored("CLI00000001", phone: "+573001234567", number: null, country: "ES");
        var bed = NewBed(foreign);

        var response = await bed.ImportAsync(
            Row(2, type: "CC", number: "1010", tags: "Nueva"),
            Row(3, "Beto", "3009999999", "CC", "3030", department: "Atlantico", city: "Barranquilla"));

        var error = ErrorOf(response, 2);
        Assert.Equal("customers.import.row.identification_type_invalid", error.Code);
        Assert.Equal("IdentificationType", error.Field);
        Assert.Equal("created", Assert.Single(response.Imported).Action);
        Assert.Null(foreign.IdentificationNumber);
        Assert.Empty(bed.Tags.Assignments);
    }

    [Fact]
    public async Task ACustomerDeactivatedMeanwhileIsARowErrorOnThePhone()
    {
        var customer = Stored("CLI08000001");
        var bed = NewBed(customer);
        bed.Repository.AfterPhoneLookup = () => customer.Deactivate(CustomerWriteDoubles.Now);

        var response = await bed.ImportAsync(Row(2, "Ana Maria"));

        var error = ErrorOf(response, 2);
        Assert.Equal("customers.import.row.customer_inactive", error.Code);
        Assert.Equal("Phone", error.Field);
        Assert.Equal("Ana", customer.Name);
    }

    // El teléfono cambió entre la consulta y la carga: la fila ya no es de ese cliente y sigue como alta.
    [Fact]
    public async Task ARowWhoseCustomerChangedPhoneMeanwhileIsANewCustomer()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);
        bed.Repository.AfterPhoneLookup = () => ChangePhone(customer, "3009999999");

        var response = await bed.ImportAsync(
            FullRow(2, "Beto", "2020"),
            Row(3, "Caro"));

        Assert.Equal("created", Assert.Single(response.Imported).Action);
        Assert.Equal("Beto", Assert.Single(bed.Repository.Added).Name);
        Assert.Equal("Ana", customer.Name);
        Assert.Equal(AltaCodes, response.Errors.Select(error => error.Code).Order(StringComparer.Ordinal));
        Assert.All(response.Errors, error => Assert.Equal(3, error.RowNumber));
    }

    [Fact]
    public async Task ARowWithTheDocumentOfACustomerThatChangedPhoneMeanwhileIsTaken()
    {
        var customer = Stored("CLI08000001");
        var bed = NewBed(customer);
        bed.Repository.AfterPhoneLookup = () => ChangePhone(customer, "3009999999");

        var response = await bed.ImportAsync(FullRow(2, "Beto", "1010"));

        Assert.Equal("customers.import.row.identification_taken", ErrorOf(response, 2).Code);
        Assert.Empty(bed.Repository.Added);
        Assert.Equal("Ana", customer.Name);
    }

    // Lo que una fila anterior le escribe al cliente cuenta como su documento para las siguientes.
    [Fact]
    public async Task ADocumentWrittenByARowWithACucIsNotOverwrittenByAPhoneRow()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010", cuc: "CLI08000001"),
            FullRow(3, "Beto", "2020"));

        Assert.Empty(response.Errors);
        Assert.Equal(["updated", "created"], response.Imported.Select(row => row.Action));
        Assert.Equal(("Ana", "1010"), (customer.Name, customer.IdentificationNumber));
        Assert.Equal("2020", Assert.Single(bed.Repository.Added).IdentificationNumber);
    }

    [Fact]
    public async Task APhoneRowWithAnotherDocumentAndWithoutCreationDataGetsTheErrorsOfANewCustomer()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010", cuc: "CLI08000001"),
            Row(3, "Beto", type: "CC", number: "2020", tags: "VIP"));

        Assert.Equal(
            [
                (3, "customers.import.row.city_required", "City"),
                (3, "customers.import.row.department_required", "Department"),
            ],
            response.Errors.Select(error => (error.RowNumber, error.Code, error.Field!))
                .OrderBy(error => error.Code, StringComparer.Ordinal));
        Assert.Equal(("Ana", "1010"), (customer.Name, customer.IdentificationNumber));
        Assert.Empty(bed.Repository.Added);
        Assert.Empty(bed.Tags.Assignments);
    }

    [Fact]
    public async Task ASecondDocumentForACustomerWithoutOneIsAnotherPerson()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010"),
            FullRow(3, "Beto", "2020"));

        Assert.Empty(response.Errors);
        Assert.Equal(["updated", "created"], response.Imported.Select(row => row.Action));
        Assert.Equal("1010", customer.IdentificationNumber);
        Assert.Equal("Beto", Assert.Single(bed.Repository.Added).Name);
    }

    // Una fila que no se escribe no le asigna documento a nadie.
    [Fact]
    public async Task ARejectedRowDoesNotLendItsDocumentToTheNextOne()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "cedula", number: "1010"),
            FullRow(3, "Ana Maria", "1010"));

        Assert.Equal("customers.import.row.identification_type_invalid", ErrorOf(response, 2).Code);
        Assert.Equal("updated", Assert.Single(response.Imported).Action);
        Assert.Equal(("Ana Maria", "1010"), (customer.Name, customer.IdentificationNumber));
        Assert.Empty(bed.Repository.Added);
    }

    private static void SeedTagsUpToTheLimit(Bed bed, Customer customer)
    {
        for (var index = 0; index < CustomerTagAssignment.MaxPerCustomer; index++)
        {
            SeedTag(bed, customer, $"Previa {index}");
        }
    }

    [Theory]
    [InlineData("CLI08000001")]
    [InlineData(null)]
    public async Task ARowOverTheTagLimitDoesNotLendItsDocument(string? cucOfTheRejectedRow)
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);
        SeedTagsUpToTheLimit(bed, customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010", cuc: cucOfTheRejectedRow, tags: "Extra"),
            FullRow(3, "Ana Maria", "2020"));

        Assert.Equal("customers.import.row.tag_limit_per_customer", ErrorOf(response, 2).Code);
        Assert.Equal("updated", Assert.Single(response.Imported).Action);
        Assert.Equal(("Ana Maria", "2020"), (customer.Name, customer.IdentificationNumber));
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ARowIsJudgedWithTheCountryThePreviousOneWrites()
    {
        var customer = Stored("CLI08000001", phone: "+34600111222", number: null, country: "ES");
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, type: "CC", number: "1010", cuc: "CLI08000001", department: "Atlantico", city: "Barranquilla"),
            Row(3, type: "CC", number: "2020", cuc: "CLI08000001"));

        Assert.Empty(response.Errors);
        Assert.Equal(["updated", "updated"], response.Imported.Select(row => row.Action));
        Assert.Equal(("CO", "2020"), (customer.Country, customer.IdentificationNumber));
    }

    [Fact]
    public async Task ALegalEntityMovedToColombiaByAPreviousRowNeedsItsNit()
    {
        var customer = Stored(
            "CLI08000001", "Iberica", "+34600111222", "B1234567", IdentificationType.Nif, country: "ES",
            personType: PersonType.Juridica);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Iberica", type: "NIT", number: "900111222", cuc: "CLI08000001", department: "Atlantico", city: "Barranquilla"),
            Row(3, "Iberica", type: "PASAPORTE", number: "AB123", cuc: "CLI08000001"));

        Assert.Equal("customers.import.row.person_type_requires_nit", ErrorOf(response, 3).Code);
        Assert.Equal(2, Assert.Single(response.Imported).RowNumber);
        Assert.Equal((IdentificationType.Nit, "900111222"), (customer.IdentificationType, customer.IdentificationNumber));
    }

    [Fact]
    public async Task ARowWithThePhoneACucRowReplacedIsANewCustomer()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana Dos", "3009999999", cuc: "CLI08000001"),
            FullRow(3, "Beto", "2020"));

        Assert.Empty(response.Errors);
        Assert.Equal(["updated", "created"], response.Imported.Select(row => row.Action));
        Assert.Equal(("Ana Dos", "3009999999", null), (customer.Name, customer.Phone, customer.IdentificationNumber));
        Assert.Equal("Beto", Assert.Single(bed.Repository.Added).Name);
    }

    [Fact]
    public async Task ARowWithTheReplacedPhoneAndWithoutCreationDataGetsTheErrorsOfANewCustomer()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana Dos", "3009999999", cuc: "CLI08000001"),
            Row(3, "Beto"));

        Assert.Equal(AltaCodes, response.Errors.Select(error => error.Code).Order(StringComparer.Ordinal));
        Assert.All(response.Errors, error => Assert.Equal(3, error.RowNumber));
        Assert.Equal("Ana Dos", customer.Name);
        Assert.Empty(bed.Repository.Added);
    }

    // Guarda: la fila que se rechaza no le cambia el teléfono a nadie.
    [Fact]
    public async Task ACucRowOverTheTagLimitDoesNotReplaceThePhone()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);
        SeedTagsUpToTheLimit(bed, customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana Dos", "3009999999", cuc: "CLI08000001", tags: "Extra"),
            Row(3, "Ana Tres"));

        Assert.Equal("customers.import.row.tag_limit_per_customer", ErrorOf(response, 2).Code);
        Assert.Equal("updated", Assert.Single(response.Imported).Action);
        Assert.Equal(("Ana Tres", "3001234567"), (customer.Name, customer.Phone));
    }

    // Guarda: el mismo número escrito de otra forma sigue siendo el suyo.
    [Fact]
    public async Task ACucRowThatWritesTheSamePhoneInAnotherFormatDoesNotReplaceIt()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana Dos", "+57 300 123 4567", cuc: "CLI08000001"),
            Row(3, "Ana Tres"));

        Assert.Empty(response.Errors);
        Assert.Equal(["updated", "updated"], response.Imported.Select(row => row.Action));
        Assert.Equal("Ana Tres", customer.Name);
        Assert.Empty(bed.Repository.Added);
    }

    // Una fila que su empresa rechaza no se escribe: ni su documento ni su teléfono cuentan para las que siguen.
    [Theory]
    [InlineData("CLI08000001", "3001234567", "1010")]
    [InlineData("CLI08000001", "3009999999", null)]
    [InlineData(null, "3001234567", "1010")]
    public async Task ARowWhoseCompanyFailsDoesNotLendItsDocumentNorItsPhone(string? cuc, string phone, string? number)
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", phone, type: number is null ? null : "CC", number: number, cuc: cuc, company: "999999999"),
            FullRow(3, "Ana Maria", "2020"));

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal("updated", Assert.Single(response.Imported).Action);
        Assert.Equal(("Ana Maria", "2020"), (customer.Name, customer.IdentificationNumber));
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ARowRejectedAsAnotherPersonIsJudgedAgain()
    {
        var customer = Stored("CLI08000001", number: null);
        var company = Stored("CLI08000002", "Verde SAS", "3007777777", "900111111", IdentificationType.Nit);
        customer.LinkToCompany(company, false, CustomerWriteDoubles.Now);
        company.Deactivate(CustomerWriteDoubles.Now);
        var bed = NewBed(customer, company);

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010", cuc: "CLI08000001", company: "999999999"),
            FullRow(3, "Ana Maria", "2020") with { CompanyIdentificationNumber = "900111111" });

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal(3, Assert.Single(response.Imported).RowNumber);
        Assert.Equal("updated", response.Imported[0].Action);
        Assert.Equal(("Ana Maria", "2020"), (customer.Name, customer.IdentificationNumber));
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ARejectionPassesTheTurnToTheNextRowWithTheSamePhone()
    {
        var customer = Stored("CLI08000001", number: null);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010", company: "999999999"),
            FullRow(3, "Beto", "2020"),
            FullRow(4, "Caro", "3030"));

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal(["updated", "created"], response.Imported.Select(row => row.Action));
        Assert.Equal(("Beto", "2020"), (customer.Name, customer.IdentificationNumber));
        Assert.Equal("Caro", Assert.Single(bed.Repository.Added).Name);
    }

    // El ejemplo sin salida perfecta: cada una de las dos filas cambia cómo se juzga la otra; la primera agota sus regresos.
    [Fact]
    public async Task RowsThatDependOnEachOtherEndWithOneErrorEach()
    {
        var customer = Stored("CLI08000001", number: null);
        var company = Stored("CLI08000002", "Verde", "3007777777", "900111111", IdentificationType.Cc);
        var bed = NewBed(customer, company);
        SeedTagsUpToTheLimit(bed, customer);
        var version = customer.Version;

        var response = await bed.ImportAsync(
            Row(2, "Ana", type: "CC", number: "1010", cuc: "CLI08000001", company: "900111111"),
            FullRow(3, "Beto", "900111111") with { IdentificationType = "NIT", Tags = "Extra" });

        Assert.Equal("customers.import.row.company_ambiguous", ErrorOf(response, 2).Code);
        Assert.Equal("customers.import.row.tag_limit_per_customer", ErrorOf(response, 3).Code);
        Assert.Equal(2, response.Errors.Count);
        Assert.Empty(response.Imported);
        Assert.Equal(("Ana", null, version), (customer.Name, customer.IdentificationNumber, customer.Version));
        Assert.Empty(bed.Repository.Added);
    }

    // Con la empresa que no existe, ninguna fila se escribe; el plan lo resuelve sin una pasada por fila.
    [Fact]
    public async Task ManyRowsWithTheSamePhoneAndAnUnknownCompanyAreAllRejected()
    {
        var customer = Stored("CLI08000001", number: null);
        var version = customer.Version;
        var bed = NewBed(customer);
        var rows = Enumerable.Range(2, 2000)
            .Select(rowNumber => FullRow(rowNumber, "Beto", $"{5000000 + rowNumber}") with { CompanyIdentificationNumber = "999999999" })
            .ToArray();

        var response = await bed.ImportAsync(rows);

        Assert.Equal(rows.Select(row => row.RowNumber), response.Errors.Select(error => error.RowNumber));
        Assert.All(response.Errors, error => Assert.Equal("customers.import.row.company_not_found", error.Code));
        Assert.Equal(("Ana", null, version), (customer.Name, customer.IdentificationNumber, customer.Version));
        Assert.Empty(response.Imported);
        Assert.Empty(bed.Repository.Added);
    }

    // X tiene contactos, así que la fila que lo actualiza no puede llevar «Empresa»: todas las de su teléfono son de él y salen
    // con su error, sin tumbar a las que no tienen problema.
    [Fact]
    public async Task RowsThatTakeTurnsOnACustomerWithContactsAreRowErrors()
    {
        var customer = Stored("CLI08000001", number: null);
        var contact = Stored("CLI08000002", "Luis", "3006666666", "2020");
        contact.LinkToCompany(customer, false, CustomerWriteDoubles.Now);
        var company = Stored("CLI08000003", "Verde SAS", "3007777777", "900111111", IdentificationType.Nit);
        var version = customer.Version;
        var bed = NewBed(customer, contact, company);
        var rows = Enumerable.Range(2, 150)
            .Select(rowNumber => FullRow(rowNumber, "Beto", $"{5000000 + rowNumber}") with { CompanyIdentificationNumber = "900111111" })
            .Append(FullRow(152, "Caro", "3030") with { Phone = "3008888888" })
            .Append(FullRow(153, "Dani", "4040") with { Phone = "3009999999", CompanyIdentificationNumber = "900111111" })
            .ToArray();

        var response = await bed.ImportAsync(rows);

        Assert.Equal(Enumerable.Range(2, 150), response.Errors.Select(error => error.RowNumber));
        Assert.All(response.Errors, error => Assert.Equal("customers.import.row.has_contacts", error.Code));
        Assert.Equal(["created", "created"], response.Imported.Select(row => row.Action));
        Assert.Equal(company.Id, Assert.Single(bed.Repository.Added, added => added.Name == "Dani").CompanyId);
        Assert.Equal(("Ana", version), (customer.Name, customer.Version));
    }

    [Fact]
    public async Task APlanThatRunsOutOfPassesWritesWhatItHad()
    {
        var company = Stored("CLI08000001", "Verde SAS", "3007777777", "900111111", IdentificationType.Nit);
        var bed = new Bed(Phones, company) { Limits = new CustomerImportLimits(10_000, MaxPlanPasses: 2) };

        var response = await bed.ImportAsync(
            FullRow(2, "Ana", "1010") with { Phone = "3001110001", CompanyIdentificationNumber = "999999999" },
            FullRow(3, "Beto", "2020") with { Phone = "3001110002", CompanyIdentificationNumber = "900111111" },
            FullRow(4, "Caro", "3030") with { Phone = "3001110003" });

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        var error = ErrorOf(response, 3);
        Assert.Equal(("customers.import.row.too_many_dependent_rows", "companyIdentificationNumber"), (error.Code, error.Field));
        Assert.Equal("created", Assert.Single(response.Imported).Action);
        Assert.Equal("Caro", Assert.Single(bed.Repository.Added).Name);
    }

    [Fact]
    public async Task ARowThatFailsByTagsAfterARejectionDoesNotHideACompany()
    {
        var customer = Stored("CLI08000001", "Verde SAS", number: "900111111", type: IdentificationType.Nit);
        var bed = NewBed(customer);
        for (var index = 0; index < CustomerTagAssignment.MaxPerCustomer - 1; index++)
        {
            SeedTag(bed, customer, $"Previa {index}");
        }

        var response = await bed.ImportAsync(
            Row(2, "Verde SAS", cuc: "CLI08000001", company: "999999999", tags: "Nueva"),
            Row(3, "Verde SAS", cuc: "CLI08000001", tags: "Otra"),
            Row(4, "Verde SAS", type: "NIT", number: "900999999", cuc: "CLI08000001", tags: "Nueva"),
            FullRow(5, "Ana", "1010") with { Phone = "3009999999", CompanyIdentificationNumber = "900111111" });

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal("customers.import.row.tag_limit_per_customer", ErrorOf(response, 4).Code);
        Assert.Equal([3, 5], response.Imported.Select(row => row.RowNumber));
        Assert.Equal(customer.Id, Assert.Single(bed.Repository.Added).CompanyId);
        Assert.Equal("900111111", customer.IdentificationNumber);
        Assert.Equal(CustomerTagAssignment.MaxPerCustomer, TagsOf(bed, customer).Count());
    }

    // El documento se vuelve a consultar con los bloqueos tomados: el que apareció mientras se esperaban es de otro cliente.
    [Fact]
    public async Task ADocumentTakenWhileWaitingForTheLocksIsTaken()
    {
        var customer = Stored("CLI08000001", number: null);
        var company = Stored("CLI08000002", "Verde SAS", "3007777777", "900111111", IdentificationType.Nit);
        var bed = NewBed(customer, company);
        bed.Repository.AfterNumberLookup = () =>
            bed.Repository.Known.Add(Stored("CLI08000009", "Otro", "3005555555", "2020"));

        var response = await bed.ImportAsync(
            Row(2, "Ana Dos", "3009999999", cuc: "CLI08000001"),
            FullRow(3, "Beto", "2020") with { CompanyIdentificationNumber = "900111111" });

        Assert.Equal("customers.import.row.identification_taken", ErrorOf(response, 3).Code);
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ATagsOnlyRowDoesNotAssignItsDocumentToTheIncompleteCustomer()
    {
        var customer = FromWhatsApp();
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Laura", type: "CC", number: "1010", tags: "VIP"),
            CompleteRow(3, number: "2020"));

        Assert.Empty(response.Errors);
        Assert.Empty(bed.Repository.Added);
        Assert.True(customer.IsComplete);
        Assert.Equal("2020", customer.IdentificationNumber);
    }

    private static readonly string[] AltaCodes =
    [
        "customers.import.row.city_required",
        "customers.import.row.department_required",
        "customers.import.row.identification_number_required",
        "customers.import.row.identification_type_required",
    ];

    private static void ChangePhone(Customer customer, string phone) =>
        customer.Update(
            customer.Name, customer.BusinessName,
            customer is { IdentificationType: { } type, IdentificationNumber: { } number }
                ? new CustomerIdentification { Type = type, Number = number }
                : null,
            customer.PersonType,
            new CustomerContactInfo
            {
                Phone = phone,
                Address = customer.Address,
                Country = "CO",
                CityId = customer.CityId,
            },
            new CustomerCommercialInfo(), null, CustomerWriteDoubles.Now, Phones);

    // Como lo deja el primer mensaje de WhatsApp: nombre, teléfono y BSUID.
    private static Customer FromWhatsApp() =>
        Customer.CreateIncomplete(
            CustomerId.New(), CustomerWriteDoubles.Tenant, "Laura", "+573001234567", "CO", "CO.1349120865530274",
            CustomerWriteDoubles.Now, Phones);

    // Como lo deja la caja del POS: con documento y teléfono, sin CUC.
    private static Customer FromRegister(string? number = "1010", string? email = null) =>
        Customer.CreateFromRegister(
            CustomerId.New(), CustomerWriteDoubles.Tenant, "Laura",
            number is null ? null : new CustomerIdentification { Type = IdentificationType.Cc, Number = number },
            "3001234567", CustomerWriteDoubles.Now, Phones, email);

    private static readonly CustomerFieldPolicy DocumentOptional =
        new(new FieldRequirement(false, true), new FieldRequirement(true, true));

    private static ExcelCustomerRow CompleteRow(int rowNumber, string name = "Laura Pérez", string? number = "1010") =>
        Row(rowNumber, name, type: number is null ? null : "CC", number: number, address: "Calle 2",
            department: "Atlantico", city: "Barranquilla", tags: "VIP");

    [Fact]
    public async Task ACompleteRowCompletesTheIncompleteCustomer()
    {
        var customer = FromWhatsApp();
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(CompleteRow(2));

        Assert.Empty(response.Errors);
        Assert.Empty(bed.Repository.Added);
        Assert.Equal(new ImportedCustomerRow(2, "08000100", "Laura Pérez", "updated", false), Assert.Single(response.Imported));
        Assert.True(customer.IsComplete);
        Assert.Equal("08000100", customer.Cuc);
        Assert.Equal((IdentificationType.Cc, "1010"), (customer.IdentificationType, customer.IdentificationNumber));
        Assert.Equal("Calle 2", Assert.Single(customer.Addresses).Address);
        Assert.Equal("CO.1349120865530274", customer.WhatsAppUserId);
        Assert.Equal(["Vip"], TagsOf(bed, customer));
    }

    [Fact]
    public async Task ARowWithoutTheCreationDataOnlyAddsItsTags()
    {
        var customer = FromWhatsApp();
        var version = customer.Version;
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Otro Nombre", tags: "VIP"),
            Row(3, "Beto", "3009999999", "CC", "3030", department: "Atlantico", city: "Barranquilla"));

        Assert.Empty(response.Errors);
        Assert.False(customer.IsComplete);
        Assert.Equal(("Laura", "+573001234567", version), (customer.Name, customer.Phone, customer.Version));
        Assert.Equal(["Vip"], TagsOf(bed, customer));
        Assert.Equal(new ImportedCustomerRow(2, null, "Otro Nombre", "updated", true), response.Imported[0]);
        Assert.Equal(("created", false), (response.Imported[1].Action, response.Imported[1].TagsOnly));
    }

    // Tarjeta 858: la fila 2 ya le dio CUC al cliente, así que el CUC solo no dice que la 3 no tocó la ficha.
    [Fact]
    public async Task ATagsOnlyRowAfterTheOneThatCompletesSaysItOnlyAddedTags()
    {
        var customer = FromWhatsApp();
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(CompleteRow(2), Row(3, "Otro Nombre", tags: "Feria"));

        Assert.Empty(response.Errors);
        Assert.Equal(
            [
                new ImportedCustomerRow(2, "08000100", "Laura Pérez", "updated", false),
                new ImportedCustomerRow(3, "08000100", "Otro Nombre", "updated", true),
            ],
            response.Imported);
        Assert.Equal("Laura Pérez", customer.Name);
    }

    [Fact]
    public async Task ATagsOnlyRowDoesNotLinkItsCompanyNorLendItsDocument()
    {
        var customer = FromWhatsApp();
        var company = Stored("CLI08000001", "Verde SAS", "3007777777", "900111111", IdentificationType.Nit);
        var bed = NewBed(customer, company);

        // Trae documento pero no ciudad: no completa, sólo etiqueta.
        var response = await bed.ImportAsync(
            Row(2, "Laura", type: "CC", number: "5555", company: "900111111", tags: "VIP"),
            Row(3, "Beto", "3009999999", "CC", "3030", department: "Atlantico", city: "Barranquilla", company: "5555"));

        Assert.Null(customer.CompanyId);
        Assert.Null(customer.IdentificationNumber);
        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 3).Code);
        Assert.Equal(2, Assert.Single(response.Imported).RowNumber);
    }

    [Fact]
    public async Task TheStoredDocumentOfAnIncompleteSurvivesItsCompletion()
    {
        var customer = FromRegister();
        var bed = new Bed(Phones, customer) { Tenants = TenantDirectory.WithPolicy(DocumentOptional) };

        var response = await bed.ImportAsync(CompleteRow(2, number: null));

        Assert.Empty(response.Errors);
        Assert.True(customer.IsComplete);
        Assert.Equal((IdentificationType.Cc, "1010"), (customer.IdentificationType, customer.IdentificationNumber));
    }

    // Un incompleto sólo puede traer guardados correo y retefuente: razón social y «Excedente Iva» se escriben al completarlo.
    [Fact]
    public async Task CompletingByPhoneKeepsWhatBlankCellsDoNotSend()
    {
        var customer = FromRegister(number: null, email: "laura@verde.co");
        customer.SetWithholdingTaxRates([RateA], CustomerWriteDoubles.Now);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            CompleteRow(2) with { Email = " ", BusinessName = " ", VatSurplus = " ", Retefuente = " " });

        Assert.Empty(response.Errors);
        Assert.True(customer.IsComplete);
        Assert.Equal("laura@verde.co", customer.Email);
        Assert.Equal([RateA], customer.WithholdingTaxRateIds);
        Assert.Null(customer.BusinessName);
        Assert.False(customer.VatSurplus);
    }

    [Fact]
    public async Task CompletingByPhoneWritesTheCellsThatAreSent()
    {
        var customer = FromRegister(number: null, email: "laura@verde.co");
        customer.SetWithholdingTaxRates([RateA], CustomerWriteDoubles.Now);
        var bed = NewBed(customer);

        var response = await bed.ImportAsync(
            CompleteRow(2) with
            {
                Email = "nuevo@verde.co", BusinessName = "Laura SAS", VatSurplus = "Si", Retefuente = "Servicios",
            });

        Assert.Empty(response.Errors);
        Assert.Equal("nuevo@verde.co", customer.Email);
        Assert.Equal("Laura SAS", customer.BusinessName);
        Assert.True(customer.VatSurplus);
        Assert.Equal([RateB], customer.WithholdingTaxRateIds);
    }

    [Fact]
    public async Task CompletingReservesOneCucPerCustomer()
    {
        var customer = FromWhatsApp();
        var bed = new Bed(Phones, customer) { Tenants = TenantDirectory.WithPolicy(DocumentOptional) };

        var response = await bed.ImportAsync(
            CompleteRow(2, "Beto", number: null) with { Phone = "3009999999" },
            CompleteRow(3, number: null),
            CompleteRow(4, number: null));

        Assert.Empty(response.Errors);
        Assert.Equal(["08000100", "08000101", "08000101"], response.Imported.Select(row => row.Cuc));
        // El consecutivo que sigue después de la importación: no quedó ninguno reservado de más.
        Assert.Equal(102, await bed.Cucs.NextAsync(CustomerWriteDoubles.Tenant, CancellationToken.None));
    }
}
