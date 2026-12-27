using Modules.Customers.Application;
using Modules.Customers.Domain;
using static Modules.Customers.UnitTests.CustomerWriteDoubles;
using Bed = Modules.Customers.UnitTests.ImportCustomersTestBed;

namespace Modules.Customers.UnitTests;

/// <summary>Spec 2026-11-10 §4.8: la columna «Empresa» de la importación, sin base. El handler recibe filas ya leídas (el
/// lector del Excel lo prueba <c>ClosedXmlCustomerImporter</c> aparte) y el doble del repositorio conoce a los clientes que
/// cada prueba arma. Lo que se mira es lo que sale: qué filas se escriben, a quién queda vinculado cada uno y el error de las
/// que no.</summary>
public sealed class ImportCustomersCompanyTests
{
    private const string Field = "companyIdentificationNumber";

    private static Customer Existing(string cuc, string name, string number, IdentificationType type = IdentificationType.Nit) =>
        Customer.Create(
            CustomerId.New(), CustomerWriteDoubles.Tenant, cuc, name, null, null,
            new CustomerIdentification { Type = type, Number = number }, null,
            new CustomerContactInfo { Phone = "3000000000", Email = "v@verde.co", Address = "Calle 1", Country = "CO", CityId = CustomerWriteDoubles.CityId },
            new CustomerCommercialInfo(), CustomerWriteDoubles.Now, new PlusNormalizer());

    private static ExcelCustomerRow Row(
        int rowNumber, string name, string number, string? company = null, string? cuc = null, string type = "NIT",
        string? tags = null, string? address = "Calle 2") =>
        new(rowNumber, cuc, name, null, type, number, "3001112233", null, address, "Atlantico", "Barranquilla", null, Retefuente: null, VatSurplus: "No", company, tags);

    // Revisión final (C1): una fila con etiquetas que el plan de empresas rechaza no puede tumbar el lote. El plan de etiquetas se
    // decide antes que el de empresas, así que hay que recortarlo a las filas que de verdad se escriben.
    [Fact]
    public async Task ARowWhoseCompanyFailsAndHasTagsIsARowErrorAndTheRestIsImported()
    {
        var bed = new Bed();

        var response = await bed.ImportAsync(
            Row(2, "Ana", "1010", "999999999", type: "CC", tags: "VIP; Solo de ana"),
            Row(3, "Beto", "2020", type: "CC", tags: "VIP"));

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal("created", Assert.Single(response.Imported).Action);
        // La etiqueta que sólo pedía la fila rechazada no se crea; la compartida se crea una vez, en tipo oración.
        Assert.Equal(["Vip"], bed.Tags.Tags.Select(tag => tag.Name));
        var beto = Created(bed, "Beto");
        Assert.Equal(beto.Id, Assert.Single(bed.Tags.Assignments).CustomerId);
        Assert.Equal("clientes.xlsx (imported=1, errors=1, companyChanged=0, tagsCreated=1)", bed.ImportedResource);
    }

    // audit.entries.resource_id es varchar(150) y la proyección es una sola para todos los tenants: un nombre de archivo largo no puede
    // tumbarla. Se recorta el nombre; los conteos (decisión del owner, 2026-11-16) se conservan enteros.
    [Fact]
    public async Task ALongFileNameIsBoundedInTheImportAuditResourceIdAndKeepsTheCounts()
    {
        var bed = new Bed();

        await bed.ImportAsync(new string('a', 296) + ".xlsx", Row(2, "Ana", "1010", type: "CC"));

        var resource = bed.ImportedResource;
        Assert.True(resource.Length <= 150, $"resourceId mide {resource.Length}");
        Assert.StartsWith("aaaa", resource, StringComparison.Ordinal);
        Assert.EndsWith(" (imported=1, errors=0, companyChanged=0, tagsCreated=0)", resource, StringComparison.Ordinal);
    }

    // Revisión final (I1): dos filas de actualización del mismo cliente (mismo Cuc, sin documento que las deduplique) con la misma
    // etiqueta no pueden agregar dos veces la misma asignación: EF revienta por clave repetida y la respuesta sería 500.
    [Fact]
    public async Task TwoUpdateRowsOfTheSameCustomerWithTheSameTagAssignItOnce()
    {
        var contact = Existing("CLI08000002", "Ana", "1010", IdentificationType.Cc);
        var bed = new Bed(contact);

        // Sin documento en las filas: con documento, la deduplicación del archivo ya frenaría la segunda.
        var response = await bed.ImportAsync(
            Row(2, "Ana", "", cuc: "CLI08000002", type: "", tags: "VIP"),
            Row(3, "Ana", "", cuc: "CLI08000002", type: "", tags: "VIP; Nueva"));

        Assert.Empty(response.Errors);
        var pairs = bed.Tags.Assignments.Select(assignment => (assignment.CustomerId, assignment.TagId)).ToArray();
        Assert.Equal(pairs.Distinct().Count(), pairs.Length);
        Assert.Equal(2, pairs.Length);
        Assert.All(pairs, pair => Assert.Equal(contact.Id, pair.CustomerId));
    }

    // Revisión final (I2): la dirección dejó de ser obligatoria en el Excel (ca9ee15c). En una fila de actualización la celda vacía
    // significa «no se envía», como el documento y la ciudad: un archivo de Cuc + nombre + celular + etiquetas no borra domicilios.
    [Fact]
    public async Task AnUpdateRowWithoutAnAddressKeepsTheStoredOne()
    {
        var contact = Existing("CLI08000002", "Ana", "1010", IdentificationType.Cc);
        var bed = new Bed(contact);

        var response = await bed.ImportAsync(Row(2, "Ana Maria", "1010", cuc: "CLI08000002", type: "CC", address: null));

        Assert.Empty(response.Errors);
        Assert.Equal("Ana Maria", contact.Name);
        Assert.Equal("Calle 1", contact.Address);
    }

    private static ImportRowError ErrorOf(ImportCustomersResponse response, int rowNumber) =>
        Assert.Single(response.Errors, error => error.RowNumber == rowNumber);

    private static Customer Created(Bed bed, string name) => Assert.Single(bed.Repository.Added, customer => customer.Name == name);

    [Fact]
    public async Task ARowIsLinkedToAnExistingCompanyByItsDocumentNumber()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(company);

        var response = await bed.ImportAsync(Row(2, "Ana", "1010", "900111111", type: "CC"));

        Assert.Empty(response.Errors);
        Assert.Equal(company.Id, Created(bed, "Ana").CompanyId);
        // El vínculo toma los mismos bloqueos que la acción de vincular y vive en una transacción que se confirma.
        Assert.Contains(bed.Repository.LockCalls, ids => ids.Contains(company.Id.Value));
        Assert.Equal(1, bed.Work.Begins);
        Assert.Equal(1, bed.Work.Commits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARowIsLinkedToACompanyThatComesInTheSameFile(bool companyRowIsAbove)
    {
        var bed = new Bed();
        var companyRow = Row(companyRowIsAbove ? 2 : 3, "Verde SAS", "900111111");
        var contactRow = Row(companyRowIsAbove ? 3 : 2, "Ana", "1010", "900111111", type: "CC");

        var response = await bed.ImportAsync(companyRowIsAbove ? [companyRow, contactRow] : [contactRow, companyRow]);

        Assert.Empty(response.Errors);
        Assert.Equal(2, response.ImportedCount);
        Assert.Equal(Created(bed, "Verde SAS").Id, Created(bed, "Ana").CompanyId);
        Assert.Null(Created(bed, "Verde SAS").CompanyId);
    }

    // Decisión del owner 2026-11-16: los vínculos que la importación cambia se cuentan en el único evento del archivo
    // (companyChanged=N en el resourceId), nunca un company_changed por contacto.
    [Fact]
    public async Task TheLinksTheImportChangesAreCountedInItsSingleEvent()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(company);

        await bed.ImportAsync(Row(2, "Ana", "1010", "900111111", type: "CC"), Row(3, "Luis", "2020", "900111111", type: "CC"));

        Assert.Empty(bed.CompanyChanges);
        Assert.Equal("clientes.xlsx (imported=2, errors=0, companyChanged=2, tagsCreated=0)", bed.ImportedResource);
    }

    [Fact]
    public async Task ALinkThatDoesNotChangeIsNotCounted()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var contact = Existing("CLI08000002", "Ana", "1010", IdentificationType.Cc);
        contact.LinkToCompany(company, false, CustomerWriteDoubles.Now);
        var bed = new Bed(company, contact);

        var response = await bed.ImportAsync(Row(2, "Ana", "1010", "900111111", cuc: "CLI08000002", type: "CC"));

        Assert.Empty(response.Errors);
        Assert.Empty(bed.CompanyChanges);
        Assert.Equal("clientes.xlsx (imported=1, errors=0, companyChanged=0, tagsCreated=0)", bed.ImportedResource);
    }

    [Fact]
    public async Task AnUnknownNumberIsARowError()
    {
        var bed = new Bed();

        var response = await bed.ImportAsync(Row(2, "Ana", "1010", "999999999", type: "CC"));

        var error = ErrorOf(response, 2);
        Assert.Equal("customers.import.row.company_not_found", error.Code);
        Assert.Equal(Field, error.Field);
        Assert.Equal("999999999", error.RowData!.CompanyIdentificationNumber);
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ANumberOwnedByTwoCustomersIsAmbiguous()
    {
        var bed = new Bed(
            Existing("CLI08000001", "Verde SAS", "900111111"),
            Existing("CLI08000002", "Verde Persona", "900111111", IdentificationType.Cc));

        var response = await bed.ImportAsync(Row(2, "Ana", "1010", "900111111", type: "CC"));

        var error = ErrorOf(response, 2);
        Assert.Equal("customers.import.row.company_ambiguous", error.Code);
        Assert.Equal(Field, error.Field);
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ANumberOfANewRowAndOfAnExistingCustomerOfAnotherTypeIsAmbiguous()
    {
        var bed = new Bed(Existing("CLI08000002", "Verde Persona", "900111111", IdentificationType.Cc));

        var response = await bed.ImportAsync(
            Row(2, "Verde SAS", "900111111"),
            Row(3, "Ana", "1010", "900111111", type: "CC"));

        var error = ErrorOf(response, 3);
        Assert.Equal("customers.import.row.company_ambiguous", error.Code);
        Assert.Equal(Field, error.Field);
        Assert.DoesNotContain(bed.Repository.Added, customer => customer.Name == "Ana");
        Assert.All(bed.Repository.Added, customer => Assert.Null(customer.CompanyId));
    }

    [Theory]
    [InlineData("inactive", "customers.import.row.company_inactive")]
    [InlineData("self", "customers.import.row.company_is_self")]
    [InlineData("contact", "customers.import.row.company_is_contact")]
    [InlineData("has_contacts", "customers.import.row.has_contacts")]
    public async Task ARuleBrokenIsARowErrorWithTheMatchingSuffix(string scenario, string code)
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var other = Existing("CLI08000002", "Otra SAS", "900222222");
        var someone = Existing("CLI08000003", "Alguien", "3003", IdentificationType.Cc);
        ExcelCustomerRow row;
        Bed bed;
        switch (scenario)
        {
            case "inactive":
                company.Deactivate(CustomerWriteDoubles.Now);
                bed = new Bed(company);
                row = Row(2, "Ana", "1010", "900111111", type: "CC");
                break;
            case "self":
                bed = new Bed(company);
                row = Row(2, "Ana", "1010", "1010", type: "CC");
                break;
            case "contact":
                // La empresa nombrada ya es contacto de otra: dos niveles.
                company.LinkToCompany(other, false, CustomerWriteDoubles.Now);
                bed = new Bed(company, other);
                row = Row(2, "Ana", "1010", "900111111", type: "CC");
                break;
            default:
                // El cliente que la fila actualiza ya tiene contactos: no puede volverse contacto.
                someone.LinkToCompany(company, false, CustomerWriteDoubles.Now);
                bed = new Bed(company, other, someone);
                row = Row(2, "Verde SAS", "900111111", "900222222", cuc: "CLI08000001");
                break;
        }

        var response = await bed.ImportAsync(row);

        var error = ErrorOf(response, 2);
        Assert.Equal(code, error.Code);
        Assert.Equal(Field, error.Field);
        Assert.Empty(bed.Repository.Added);
        Assert.Equal(0, response.ImportedCount);
    }

    [Fact]
    public async Task TwoRowsNamingEachOtherAreBothRejected()
    {
        var bed = new Bed();

        var response = await bed.ImportAsync(
            Row(2, "Ana", "1010", "2020", type: "CC"),
            Row(3, "Beto", "2020", "1010", type: "CC"));

        Assert.Equal("customers.import.row.company_is_contact", ErrorOf(response, 2).Code);
        Assert.Equal("customers.import.row.company_is_contact", ErrorOf(response, 3).Code);
        Assert.Equal(Field, ErrorOf(response, 2).Field);
        // Ninguna quedó a medias: ni vinculada ni escrita.
        Assert.Empty(bed.Repository.Added);
        Assert.Equal(0, response.ImportedCount);
    }

    [Fact]
    public async Task ARowNamingItsOwnDocumentIsRejectedAndTheRestOfTheFileGoesThrough()
    {
        var bed = new Bed();

        var response = await bed.ImportAsync(
            Row(2, "Ana", "1010", "1010", type: "CC"),
            Row(3, "Verde SAS", "900111111"));

        Assert.Equal("customers.import.row.company_is_self", ErrorOf(response, 2).Code);
        Assert.Equal(["Verde SAS"], bed.Repository.Added.Select(customer => customer.Name));
    }

    [Fact]
    public async Task AChainOfThreeLinksTheFirstContactAndRejectsTheOneThatNamesIt()
    {
        var bed = new Bed();

        // C nombra a X como su empresa; Z nombra a C. Un solo nivel: C queda contacto de X, y Z no puede tener por empresa a un contacto.
        var response = await bed.ImportAsync(
            Row(2, "X SAS", "900111111"),
            Row(3, "C", "1010", "900111111", type: "CC"),
            Row(4, "Z", "2020", "1010", type: "CC"));

        Assert.Equal("customers.import.row.company_is_contact", ErrorOf(response, 4).Code);
        Assert.Equal(Created(bed, "X SAS").Id, Created(bed, "C").CompanyId);
        Assert.DoesNotContain(bed.Repository.Added, customer => customer.Name == "Z");
    }

    [Fact]
    public async Task AnEmptyCompanyCellKeepsAnExistingLink()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var contact = Existing("CLI08000002", "Ana", "1010", IdentificationType.Cc);
        contact.LinkToCompany(company, false, CustomerWriteDoubles.Now);
        var bed = new Bed(company, contact);

        var response = await bed.ImportAsync(Row(2, "Ana Maria", "1010", company: null, cuc: "CLI08000002", type: "CC"));

        Assert.Empty(response.Errors);
        Assert.Equal("updated", Assert.Single(response.Imported).Action);
        Assert.Equal("Ana Maria", contact.Name);
        Assert.Equal(company.Id, contact.CompanyId);
    }

    [Fact]
    public async Task AFailedCompanyLeavesTheRowUnwritten()
    {
        var contact = Existing("CLI08000002", "Ana", "1010", IdentificationType.Cc);
        var version = contact.Version;
        var bed = new Bed(contact);

        var response = await bed.ImportAsync(Row(2, "Ana Maria", "1010", "999999999", cuc: "CLI08000002", type: "CC"));

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        // Ni creada ni actualizada: el nombre y la versión siguen como estaban.
        Assert.Equal("Ana", contact.Name);
        Assert.Equal(version, contact.Version);
        Assert.Empty(bed.Repository.Added);
        Assert.Empty(response.Imported);
    }

    [Fact]
    public async Task ARowThatNamesARejectedCompanyRowIsRejectedToo()
    {
        // La empresa de la fila 2 falla (su Cuc no existe): quien la nombra no puede quedar vinculado a un cliente que no se escribió.
        var bed = new Bed();

        var response = await bed.ImportAsync(
            Row(2, "Verde SAS", "900111111", cuc: "CLI0800009Z"),
            Row(3, "Ana", "1010", "900111111", type: "CC"));

        Assert.Equal("customers.import.row.cuc_not_found", ErrorOf(response, 2).Code);
        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 3).Code);
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ARowNamingAFileCompanyThatTheCompanyRulesRejectedIsRejectedToo()
    {
        var bed = new Bed();

        // X nombra una empresa que no existe y se rechaza: Z, que nombra a X, no puede quedar vinculada a una fila que no se escribe.
        var response = await bed.ImportAsync(
            Row(2, "X SAS", "900111111", "999999999"),
            Row(3, "Z", "2020", "900111111", type: "CC"));

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 3).Code);
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ANumberIsLookedUpOnceForTheWholeFile()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(company);

        await bed.ImportAsync(
            Row(2, "Ana", "1010", "900111111", type: "CC"),
            Row(3, "Beto", "2020", "900111111", type: "CC"));

        Assert.Single(bed.Repository.IdentificationNumberLookups);
    }

    [Fact]
    public async Task EveryCustomerTheFileUpdatesIsInTheSingleOrderedLockCall()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var plain = Existing("CLI08000002", "Plano SAS", "900333333");
        var bed = new Bed(company, plain);

        // La fila 2 actualiza a un cliente sin celda «Empresa» (ni nadie que la nombre): igual entra en el bloqueo.
        var response = await bed.ImportAsync(
            Row(2, "Plano SAS", "900333333", cuc: "CLI08000002"),
            Row(3, "Ana", "1010", "900111111", type: "CC"));

        Assert.Empty(response.Errors);
        var locked = Assert.Single(bed.Repository.LockCalls);
        Assert.Contains(plain.Id.Value, locked);
        Assert.Contains(company.Id.Value, locked);
    }

    [Fact]
    public async Task AMergedCompanyIsCompanyNotFoundEvenWhenTheRowIsAlreadyLinkedToIt()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var survivor = Existing("CLI08000002", "Otra SAS", "900222222");
        var person = Existing("CLI08000003", "Ana", "1010", IdentificationType.Cc);
        person.LinkToCompany(company, false, CustomerWriteDoubles.Now);
        CustomerMergePlan.Create(survivor, [company]).MarkMerged(CustomerWriteDoubles.Now);
        var bed = new Bed(company, survivor, person);
        bed.Repository.IncludeMergedInNumberLookup = true;

        var response = await bed.ImportAsync(Row(2, "Ana", "1010", "900111111", cuc: "CLI08000003", type: "CC"));

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal(0, response.ImportedCount);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("NIT", "900111111")]
    public async Task TwoRowsOfTheSameCustomerAreOneCompany(string typeOfTheFirst, string numberOfTheFirst)
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(company);

        var response = await bed.ImportAsync(
            Row(2, "Verde SAS", numberOfTheFirst, cuc: "CLI08000001", type: typeOfTheFirst),
            Row(3, "Verde SAS", "", cuc: "CLI08000001", type: ""),
            Row(4, "Ana", "1010", "900111111", type: "CC"));

        Assert.Empty(response.Errors);
        Assert.Equal(company.Id, Created(bed, "Ana").CompanyId);
    }

    [Fact]
    public async Task ACompanyThatAnotherOfItsRowsMakesAContactIsNotACompany()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var parent = Existing("CLI08000002", "Grupo SAS", "900222222");
        var bed = new Bed(company, parent);

        var response = await bed.ImportAsync(
            Row(2, "Verde SAS", "", "900222222", cuc: "CLI08000001", type: ""),
            Row(3, "Verde SAS", "", cuc: "CLI08000001", type: ""),
            Row(4, "Ana", "1010", "900111111", type: "CC"));

        Assert.Equal("customers.import.row.company_is_contact", Assert.Single(response.Errors).Code);
        Assert.Equal([2, 3], response.Imported.Select(row => row.RowNumber));
        Assert.Equal(parent.Id, company.CompanyId);
        Assert.Empty(bed.Repository.Added);
    }

    [Fact]
    public async Task ANumberMovedByARejectedRowStillFindsItsCompany()
    {
        var company = Existing("CLI08000001", "Verde SAS", "800111111");
        var bed = new Bed(company);

        var response = await bed.ImportAsync(
            Row(2, "Verde SAS", "801111111", "999999999", cuc: "CLI08000001"),
            Row(3, "Ana", "1010", "800111111", type: "CC"));

        Assert.Equal("customers.import.row.company_not_found", Assert.Single(response.Errors).Code);
        Assert.Equal(company.Id, Created(bed, "Ana").CompanyId);
        Assert.Equal("800111111", company.IdentificationNumber);
    }

    [Fact]
    public async Task ATagSharedWithARejectedRowIsStillAssigned()
    {
        var customer = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(customer);

        var response = await bed.ImportAsync(
            Row(2, "Verde SAS", "", "999999999", cuc: "CLI08000001", type: "", tags: "Nueva"),
            Row(3, "Verde SAS", "", cuc: "CLI08000001", type: "", tags: "Nueva"));

        Assert.Equal("customers.import.row.company_not_found", Assert.Single(response.Errors).Code);
        var tag = Assert.Single(bed.Tags.Tags);
        var assignment = Assert.Single(bed.Tags.Assignments);
        Assert.Equal(("Nueva", customer.Id, tag.Id), (tag.Name, assignment.CustomerId, assignment.TagId));
    }

    [Fact]
    public async Task ACompanyThatChangedItsNumberMeanwhileIsNotFound()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(company);
        bed.Repository.AfterNumberLookup = () =>
            typeof(Customer).GetProperty(nameof(Customer.IdentificationNumber))!.SetValue(company, "900999999");

        var response = await bed.ImportAsync(Row(2, "Ana", "1010", "900111111", type: "CC"));

        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Empty(bed.Repository.Added);
    }

    // Una fila de un cliente que ya existe, sin documento propio: sólo su CUC y la empresa que nombra.
    private static ExcelCustomerRow Update(int rowNumber, string cuc, string? company = null, string number = "") =>
        Row(rowNumber, cuc, number, company, cuc: cuc, type: number.Length == 0 ? "" : "NIT");

    [Fact]
    public async Task ACompanyWhoseOwnRowIsRejectedIsStillFound()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(company);

        var response = await bed.ImportAsync(
            Update(2, "CLI08000001", "999999999"),
            Row(3, "Ana", "1010", "900111111", type: "CC"));

        Assert.Equal("customers.import.row.company_not_found", Assert.Single(response.Errors).Code);
        Assert.Equal(company.Id, Created(bed, "Ana").CompanyId);
    }

    [Fact]
    public async Task ARejectedNewCustomerDoesNotMakeACompanyAmbiguous()
    {
        var company = Existing("CLI08000001", "Verde SAS", "900111111");
        var bed = new Bed(company);

        var response = await bed.ImportAsync(
            Row(2, "Otro", "900111111", "999999999", type: "CC"),
            Row(3, "Ana", "1010", "900111111", type: "CC"));

        Assert.Equal("customers.import.row.company_not_found", Assert.Single(response.Errors).Code);
        Assert.Equal(company.Id, Created(bed, "Ana").CompanyId);
        Assert.Single(bed.Repository.Added);
    }

    [Fact]
    public async Task ARejectedContactIsStillACompany()
    {
        var group = Existing("CLI08000001", "Grupo", "900111111");
        var x = Existing("CLI08000002", "X", "900222222");
        var c = Existing("CLI08000003", "C", "900333333");
        var bed = new Bed(group, x, c);

        var response = await bed.ImportAsync(
            Update(2, "CLI08000002", "900111111"),
            Update(3, "CLI08000003", "900222222"),
            Row(4, "Ana", "1010", "900333333", type: "CC"));

        var error = Assert.Single(response.Errors);
        Assert.Equal((3, "customers.import.row.company_is_contact"), (error.RowNumber, error.Code));
        Assert.Equal(group.Id, x.CompanyId);
        Assert.Equal(c.Id, Created(bed, "Ana").CompanyId);
    }

    [Fact]
    public async Task ACompanyThatBecomesAContactAfterAllIsNotACompany()
    {
        var x = Existing("CLI08000001", "X", "900111111");
        var bed = new Bed(x);

        var response = await bed.ImportAsync(
            Update(2, "CLI08000001", "999999999", "901111111"),
            Row(3, "Ene", "3030", "900111111", type: "CC"),
            Row(4, "Ana", "1010", "3030", type: "CC"));

        Assert.Equal(x.Id, Created(bed, "Ene").CompanyId);
        Assert.Equal("customers.import.row.company_not_found", ErrorOf(response, 2).Code);
        Assert.Equal("customers.import.row.company_is_contact", ErrorOf(response, 4).Code);
    }

    [Fact]
    public async Task ARowAboveTheRejectedOneAlsoFindsItsCompany()
    {
        var x = Existing("CLI08000001", "X", "900111111");
        var bed = new Bed(x);

        var response = await bed.ImportAsync(
            Row(2, "Ana", "1010", "900111111", type: "CC"),
            Update(3, "CLI08000001", "999999999", "901111111"));

        Assert.Equal(3, Assert.Single(response.Errors).RowNumber);
        Assert.Equal(x.Id, Created(bed, "Ana").CompanyId);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ExistingCustomersNamingEachOtherAreRejectedWithoutDraggingOthers(int length)
    {
        var customers = Enumerable.Range(1, length)
            .Select(index => Existing($"CLI0800000{index}", $"C{index}", $"90011111{index}"))
            .ToArray();
        var bed = new Bed(customers);
        var rows = Enumerable.Range(1, length)
            .Select(index => Update(index + 1, $"CLI0800000{index}", $"90011111{(index % length) + 1}"))
            .Append(Row(length + 2, "Ana", "1010", "900111111", type: "CC"))
            .ToArray();

        var response = await bed.ImportAsync(rows);

        Assert.Equal(Enumerable.Range(2, length), response.Errors.Select(error => error.RowNumber));
        Assert.All(response.Errors, error => Assert.Equal("customers.import.row.company_is_contact", error.Code));
        Assert.Equal(customers[0].Id, Created(bed, "Ana").CompanyId);
        Assert.All(customers, customer => Assert.Null(customer.CompanyId));
    }

    [Fact]
    public async Task AChainOfExistingCustomersKeepsTheOnesThatFit()
    {
        var group = Existing("CLI08000001", "Grupo", "900111111");
        var x = Existing("CLI08000002", "X", "900222222");
        var c3 = Existing("CLI08000003", "C3", "900333333");
        var c2 = Existing("CLI08000004", "C2", "900444444");
        var c1 = Existing("CLI08000005", "C1", "900555555");
        var bed = new Bed(group, x, c3, c2, c1);

        var response = await bed.ImportAsync(
            Update(2, "CLI08000005", "900444444"),
            Update(3, "CLI08000004", "900333333"),
            Update(4, "CLI08000003", "900222222"),
            Update(5, "CLI08000002", "900111111"));

        Assert.Equal([2, 4], response.Errors.Select(error => error.RowNumber));
        Assert.All(response.Errors, error => Assert.Equal("customers.import.row.company_is_contact", error.Code));
        Assert.Equal((group.Id, c3.Id), (x.CompanyId, c2.CompanyId));
        Assert.Equal((null, null), (c1.CompanyId, c3.CompanyId));
    }

    [Fact]
    public async Task AFileWithoutAnyCompanyCellNeitherLocksNorOpensATransaction()
    {
        var bed = new Bed();

        var response = await bed.ImportAsync(Row(2, "Ana", "1010", type: "CC"));

        Assert.Empty(response.Errors);
        Assert.Empty(bed.Repository.LockCalls);
        Assert.Equal(0, bed.Work.Begins);
        Assert.Equal(1, bed.Work.Saves);
    }
}
