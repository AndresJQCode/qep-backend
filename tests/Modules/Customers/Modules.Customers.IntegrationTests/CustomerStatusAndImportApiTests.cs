using System.Net;
using System.Net.Http.Json;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure;
using Modules.Geography.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

public sealed class CustomerStatusAndImportApiTests(SharedCustomersHost sharedHost) : IClassFixture<SharedCustomersHost>
{
    private static Task<HttpResponseMessage> DeactivateAsync(HttpClient client, Guid id) =>
        client.PostAsync(
            $"{CustomersUrl()}/{id}/deactivate",
            content: null,
            TestContext.Current.CancellationToken);

    private static Task<HttpResponseMessage> ActivateAsync(HttpClient client, Guid id) =>
        client.PostAsync(
            $"{CustomersUrl()}/{id}/activate",
            content: null,
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task DeactivateReturnsTheUpdatedCustomer()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);

        var response = await DeactivateAsync(client, created.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        Assert.False(customer.IsActive);
    }

    [Fact]
    public async Task DeactivatingTwiceIsRejected()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        (await DeactivateAsync(client, created.Id)).EnsureSuccessStatusCode();

        var response = await DeactivateAsync(client, created.Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.already_inactive", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInactiveCustomerCannotBeEdited()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        (await DeactivateAsync(client, created.Id)).EnsureSuccessStatusCode();

        var response = await PutCustomerAsync(client, created.Id, NewCustomerBody(city.CityId, classification.Id, name: "Otro nombre"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.inactive", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// Sin <c>/activate</c>, inactivar seria irreversible: el PUT abre con <c>EnsureActive</c> y
    /// nada devolveria <c>IsActive</c> a true. `CLI-01` no lista el verbo — existe porque es la
    /// falta que `CAT-07` tuvo que corregir en producto despues de entregarlo.
    /// </summary>
    [Fact]
    public async Task ActivateRestoresEditability()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        (await DeactivateAsync(client, created.Id)).EnsureSuccessStatusCode();

        var activated = await ActivateAsync(client, created.Id);
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);

        var response = await PutCustomerAsync(client, created.Id, NewCustomerBody(city.CityId, classification.Id, name: "Verde Esencial S.A."));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Inactivar no libera el documento: IX_customers_tenant_identification sólo filtra a los
    // fusionados (`merged_into_id IS NULL`, spec 2026-10-24), no a los inactivos. De eso depende
    // que reactivar no tenga que revalidar unicidad; si alguien amplía el filtro a `is_active`,
    // esta prueba avisa.
    [Fact]
    public async Task DeactivatingDoesNotFreeTheIdentification()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        (await DeactivateAsync(client, created.Id)).EnsureSuccessStatusCode();

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, classification.Id, name: "Otro Cliente"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    // Activar es administrar: no estrena permiso propio, pero tampoco lo alcanza el de lectura.
    [Fact]
    public async Task DeactivateWithOnlyTheReadPermissionIsForbidden()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var reader = CreateClient(
            factory, SubjectId, TenantId, CustomersPermissions.CustomerRead);
        var city = await EnsureCityAsync(manager);
        var classification = await CreateClassificationAsync(manager);
        var created = await CreateCustomerAsync(manager, city.CityId, classification.Id);

        var response = await DeactivateAsync(reader, created.Id);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Basura ASCII con extension de Excel: alcanza para las pruebas que se frenan ANTES del
    // parseo real (permiso, extension) — no sirve para nada que necesite un workbook valido.
    private static MultipartFormDataContent GarbageUpload(string fileName, int sizeInBytes = 32)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(new string('x', sizeInBytes)));
        content.Add(file, "file", fileName);
        return content;
    }

    private static Task<HttpResponseMessage> PostImportAsync(
        HttpClient client, MultipartFormDataContent upload) =>
        client.PostAsync($"{CustomersUrl()}/import", upload, TestContext.Current.CancellationToken);

    /// <summary>
    /// El camino feliz de la Fase 5: un Excel real, con filas 100% validas, importa cada una,
    /// emite CUCs secuenciales (el mismo bloque reservado de una sola vez con
    /// <c>ICucGenerator.NextBatchAsync</c>) y resuelve ciudad/departamento/clasificacion por
    /// nombre.
    /// </summary>
    [Fact]
    public async Task ImportCustomersWithAllValidRowsCreatesEveryCustomer()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        // El importador solo tiene CustomerRead + CustomerImport: crear la clasificacion de
        // referencia necesita ClassificationManage, que es del manager, no del importador — los
        // dos permisos son deliberadamente distintos (CustomersPermissions.CustomerImport).
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Verde Esencial S.A.S.",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.111.111-1",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name),
                new ExcelRowInput(
                    Name: "Azul Comercial Ltda.",
                    IdentificationType: "CC",
                    IdentificationNumber: "1020304050",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("completed", result.Status);
        Assert.Equal(2, result.TotalRows);
        Assert.Equal(2, result.ImportedCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Imported.Count);

        // Los CUCs son secuenciales: el bloque se reserva de una vez y se asigna en el orden en
        // que las filas aparecen en el archivo.
        var expectedFirstCuc = $"{classification.Prefix}{city.DepartmentDivipolaCode}000001";
        var expectedSecondCuc = $"{classification.Prefix}{city.DepartmentDivipolaCode}000002";
        Assert.Equal(2, result.Imported[0].RowNumber);
        Assert.Equal(expectedFirstCuc, result.Imported[0].Cuc);
        Assert.Equal("created", result.Imported[0].Action);
        Assert.Equal(3, result.Imported[1].RowNumber);
        Assert.Equal(expectedSecondCuc, result.Imported[1].Cuc);
        Assert.Equal("created", result.Imported[1].Action);

        var page = await ListAsync(client, string.Empty);
        Assert.Equal(2, page.Items.Count);
        // `City?.Name` y no `City.Name`: la importacion masiva sólo da de alta clientes
        // colombianos (sus columnas son Departamento y Ciudad, resueltas contra DIVIPOLA), asi
        // que nunca es nula acá — pero el tipo lo admite desde que existe el pais.
        Assert.Contains(page.Items, item => item.Cuc == expectedFirstCuc && item.City?.Name == city.CityName);
        Assert.Contains(page.Items, item =>
            item.Cuc == expectedSecondCuc && item.Classification?.Name == classification.Name);
    }

    /// <summary>
    /// Review Focus 3: con documento y ciudad opcionales al guardar, dos filas sin documento ni ciudad en el mismo
    /// archivo conviven (sin <c>duplicate_in_file</c>) y nacen con CUC de departamento <c>00</c>.
    /// </summary>
    [Fact]
    public async Task AnImportWithTwoRowsWithoutDocumentCreatesBothWhenAllowed()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        await SeedTenantAsync(factory);
        await SetTenantCustomerFieldPolicyAsync(factory, false, true, false, true);
        using var client = CreateImporter(factory);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Sin Documento Uno",
                    IdentificationType: null,
                    IdentificationNumber: null,
                    Department: null,
                    City: null),
                new ExcelRowInput(
                    Name: "Sin Documento Dos",
                    IdentificationType: null,
                    IdentificationNumber: null,
                    Department: null,
                    City: null)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(2, result.ImportedCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal("00000001", result.Imported[0].Cuc);
        Assert.Equal("00000002", result.Imported[1].Cuc);
    }

    /// <summary>
    /// La clasificacion es opcional (decision 2026-10-19, <c>Customer.cs</c>): una fila sin ella
    /// crea el cliente con un CUC sin prefijo (departamento + consecutivo) y sin clasificacion.
    /// </summary>
    [Fact]
    public async Task ImportingARowWithoutClassificationCreatesTheCustomerWithAnUnprefixedCuc()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Sin Clasificacion S.A.S.",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.222.222-2",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: null)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(0, result.ErrorCount);
        var imported = Assert.Single(result.Imported);
        Assert.Equal($"{city.DepartmentDivipolaCode}000001", imported.Cuc);
        Assert.Equal(8, imported.Cuc?.Length);

        var page = await ListAsync(client, string.Empty);
        var item = Assert.Single(page.Items);
        Assert.Equal(imported.Cuc, item.Cuc);
        Assert.Null(item.Classification);
    }

    /// <summary>Opcional no es "cualquier cosa": un nombre dado que no existe sigue fallando la fila.</summary>
    [Fact]
    public async Task ImportingARowWithAnUnknownClassificationStillFails()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: "Clasificacion Que No Existe")
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(0, result.ImportedCount);
        var error = Assert.Single(result.Errors);
        Assert.Equal("customers.import.row.classification_not_found", error.Code);
        Assert.Empty((await ListAsync(client, string.Empty)).Items);
    }

    /// <summary>
    /// El caso central de la Fase 5: un archivo con una mezcla de filas validas e invalidas no
    /// pierde las buenas por las malas. Cubre los seis motivos de error de fila que el slice
    /// promete: campo vacio, departamento inexistente, ciudad que no pertenece al departamento
    /// indicado, clasificacion inexistente, duplicado dentro del archivo y duplicado contra la
    /// base.
    /// </summary>
    [Fact]
    public async Task ImportCustomersWithAMixOfValidAndInvalidRowsKeepsTheValidOnes()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        // El setup (crear la clasificacion y el cliente preexistente) necesita ClassificationManage
        // y CustomerManage, que el importador no tiene — solo CustomerRead + CustomerImport.
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var here = cities[0];
        var elsewhere = cities[1];
        var classification = await CreateClassificationAsync(manager);

        // Una identificacion que ya existe en la base, para el caso "duplicado contra la base".
        var existing = await CreateCustomerAsync(
            manager, here.CityId, classification.Id, identificationNumber: "900.999.999-9");

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                // Fila 2: valida.
                new ExcelRowInput(
                    Name: "Cliente Valido",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.111.111-1",
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name),
                // Fila 3: nombre vacio.
                new ExcelRowInput(
                    Name: null,
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.222.222-2",
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name),
                // Fila 4: departamento inexistente.
                new ExcelRowInput(
                    Name: "Cliente Depto Invalido",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.333.333-3",
                    Department: "Departamento Que No Existe",
                    City: here.CityName,
                    Classification: classification.Name),
                // Fila 5: la ciudad existe, pero no en el departamento indicado.
                new ExcelRowInput(
                    Name: "Cliente Ciudad Cruzada",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.444.444-4",
                    Department: here.DepartmentName,
                    City: elsewhere.CityName,
                    Classification: classification.Name),
                // Fila 6: clasificacion inexistente.
                new ExcelRowInput(
                    Name: "Cliente Clasificacion Invalida",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.555.555-5",
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: "Clasificacion Que No Existe"),
                // Fila 7: duplicado dentro del archivo de la fila 2.
                new ExcelRowInput(
                    Name: "Cliente Duplicado En Archivo",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.111.111-1",
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name),
                // Fila 8: identificacion que ya existe en la base.
                new ExcelRowInput(
                    Name: "Cliente Ya Existe",
                    IdentificationType: "NIT",
                    IdentificationNumber: existing.IdentificationNumber,
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("completed_with_errors", result.Status);
        Assert.Equal(7, result.TotalRows);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(6, result.ErrorCount);
        Assert.Equal(2, result.Imported[0].RowNumber);
        Assert.Equal("Cliente Valido", result.Imported[0].Name);

        Assert.Contains(result.Errors, error =>
            error.RowNumber == 3 && error.Code == "customers.import.row.name_required");
        Assert.Contains(result.Errors, error =>
            error.RowNumber == 4 && error.Code == "customers.import.row.city_not_found");
        Assert.Contains(result.Errors, error =>
            error.RowNumber == 5 && error.Code == "customers.import.row.city_not_found");
        Assert.Contains(result.Errors, error =>
            error.RowNumber == 6 && error.Code == "customers.import.row.classification_not_found");
        Assert.Contains(result.Errors, error =>
            error.RowNumber == 7 && error.Code == "customers.import.row.duplicate_in_file");
        Assert.Contains(result.Errors, error =>
            error.RowNumber == 8 && error.Code == "customers.import.row.identification_taken");

        // `RowData` viaja para todas las filas con error, no solo `city_not_found`: es lo que
        // deja al modal de errores del frontend mostrar que habia puesto la persona y ofrecer
        // corregirlo ahi mismo, sin volver al Excel.
        var nameRequiredError = Assert.Single(
            result.Errors, error => error.RowNumber == 3);
        Assert.NotNull(nameRequiredError.RowData);
        Assert.Equal("900.222.222-2", nameRequiredError.RowData!.IdentificationNumber);

        var duplicateError = Assert.Single(
            result.Errors, error => error.RowNumber == 7);
        Assert.NotNull(duplicateError.RowData);
        Assert.Equal("Cliente Duplicado En Archivo", duplicateError.RowData!.Name);

        var identificationTakenError = Assert.Single(
            result.Errors, error => error.RowNumber == 8);
        Assert.NotNull(identificationTakenError.RowData);
        Assert.Equal("Cliente Ya Existe", identificationTakenError.RowData!.Name);

        // Nada se pierde: la unica fila valida se creo, y las seis invalidas no dejaron rastro.
        var page = await ListAsync(client, string.Empty);
        Assert.Equal(2, page.Items.Count); // el "existing" creado antes del import + la fila 2.
        Assert.Contains(page.Items, item => item.Name == "Cliente Valido");
    }

    /// <summary>
    /// Fase 8: una fila con la columna Cuc llena de un cliente existente lo actualiza en vez de
    /// crear uno nuevo — reemplazo total, mismas reglas que el PUT de un cliente.
    /// </summary>
    [Fact]
    public async Task ImportRowWithAnExistingCucUpdatesThatCustomerInsteadOfCreatingANewOne()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var existing = await CreateCustomerAsync(manager, city.CityId, classification.Id);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: existing.Cuc,
                    Name: "Nombre Actualizado",
                    IdentificationType: existing.IdentificationType,
                    IdentificationNumber: existing.IdentificationNumber,
                    Phone: "3009998877",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("completed", result.Status);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal("updated", result.Imported[0].Action);
        Assert.Equal(existing.Cuc, result.Imported[0].Cuc);

        // Ni un cliente nuevo (sigue habiendo uno solo) ni el Cuc cambio — solo el nombre y el
        // telefono, que es lo que la fila traia distinto.
        var page = await ListAsync(client, string.Empty);
        var item = Assert.Single(page.Items);
        Assert.Equal(existing.Cuc, item.Cuc);
        Assert.Equal("Nombre Actualizado", item.Name);
        Assert.Equal("3009998877", item.Phone);
    }

    /// <summary>
    /// Una fila de actualizacion (Cuc lleno) con documento y departamento+ciudad vacios significa "no enviado": con la
    /// politica relajada conserva el documento y la ciudad guardados en vez de borrarlos.
    /// </summary>
    [Fact]
    public async Task AnUpdateRowWithBlankDocumentAndCityKeepsTheStoredOnes()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        await SeedTenantAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var existing = await CreateCustomerAsync(manager, city.CityId, classification.Id);
        await SetTenantCustomerFieldPolicyAsync(factory, false, true, false, true);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: existing.Cuc,
                    Name: "Nombre Actualizado",
                    IdentificationType: null,
                    IdentificationNumber: null,
                    Department: null,
                    City: null,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal("updated", Assert.Single(result.Imported).Action);

        var item = await GetAsync(client, existing.Id);
        Assert.Equal("Nombre Actualizado", item.Name);
        Assert.Equal(existing.IdentificationType, item.IdentificationType);
        Assert.Equal(existing.IdentificationNumber, item.IdentificationNumber);
        Assert.Equal(city.CityName, item.City?.Name);
    }

    /// <summary>
    /// Un cliente que nunca tuvo documento ni ciudad se puede reimportar con la politica estricta: la fila de
    /// actualizacion en blanco no exige lo que el cliente nunca tuvo (opcion B).
    /// </summary>
    [Fact]
    public async Task AnUpdateRowForALegacyCustomerWithoutDocumentOrCityPassesUnderTheDefaultPolicy()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        await SeedTenantAsync(factory);
        await SetTenantCustomerFieldPolicyAsync(factory, false, true, false, true);
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var classification = await CreateClassificationAsync(manager);
        var created = await manager.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Legado S.A.S.",
                identificationType = (string?)null,
                identificationNumber = (string?)null,
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = (Guid?)null,
                classificationId = classification.Id,
                withRetention = false,
                vatSurplus = false
            },
            TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        var legacy = await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(legacy);
        await SetTenantCustomerFieldPolicyAsync(factory, true, true, true, true);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: legacy.Cuc,
                    Name: "Legado Actualizado",
                    IdentificationType: null,
                    IdentificationNumber: null,
                    Department: null,
                    City: null,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal("updated", Assert.Single(result.Imported).Action);
    }

    /// <summary>
    /// La clasificacion es opcional al crear, pero en una actualizacion la celda vacia no es "quitarla": reimportar un archivo
    /// sin esa columna llena no puede borrarle la clasificacion al cliente ni sacarle el prefijo al CUC. El caso de alta sin
    /// clasificacion lo fija <see cref="ImportingARowWithoutClassificationCreatesTheCustomerWithAnUnprefixedCuc"/>.
    /// </summary>
    [Fact]
    public async Task ImportRowWithAnExistingCucAndNoClassificationKeepsTheCustomersClassificationAndCuc()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var existing = await CreateCustomerAsync(manager, city.CityId, classification.Id);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: existing.Cuc,
                    Name: "Nombre Actualizado",
                    IdentificationType: existing.IdentificationType,
                    IdentificationNumber: existing.IdentificationNumber,
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: null)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(("updated", existing.Cuc), (result.Imported.Single().Action, result.Imported.Single().Cuc));

        var item = Assert.Single((await ListAsync(client, string.Empty)).Items);
        Assert.Equal("Nombre Actualizado", item.Name);
        Assert.Equal(existing.Cuc, item.Cuc);
        Assert.Equal(classification.Name, item.Classification?.Name);
    }

    /// <summary>
    /// El pedido es explicito: traer Cuc en una fila pide una actualizacion. Si no hay a quien
    /// actualizar, la fila falla — no cae a crear un cliente nuevo con ese Cuc inventado.
    /// </summary>
    [Fact]
    public async Task ImportRowWithACucThatMatchesNoCustomerFailsWithoutCreatingAnything()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: "CLI08999999",
                    IdentificationNumber: "900.777.777-7",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.ImportedCount);
        Assert.Contains(result.Errors, error => error.Code == "customers.import.row.cuc_not_found");

        var page = await ListAsync(client, string.Empty);
        Assert.Empty(page.Items);
    }

    /// <summary>
    /// Una fila de actualizacion que conserva su propia identificacion no puede marcarse como
    /// "tomada por otro cliente" — el dueno existente de esa identificacion es el mismo cliente
    /// que la fila esta actualizando.
    /// </summary>
    [Fact]
    public async Task ImportRowUpdatingACustomerWithItsOwnIdentificationDoesNotFailAsTaken()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var existing = await CreateCustomerAsync(manager, city.CityId, classification.Id);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: existing.Cuc,
                    Name: existing.Name,
                    IdentificationType: existing.IdentificationType,
                    IdentificationNumber: existing.IdentificationNumber,
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("completed", result.Status);
        Assert.Equal(1, result.ImportedCount);
        Assert.Empty(result.Errors);
    }

    // Spec 2026-10-24 §3.3 y D-F6 (desvío F10): el CUC impreso de un fusionado no lo actualiza; la fila falla con su propio
    // código y trae el CUC del que quedó en un campo, para que el frontend arme el texto sin leer el mensaje. Las demás
    // filas traen el campo en null.
    [Fact]
    public async Task ARowWithTheCucOfAMergedFailsWithCustomerMergedAndTheSurvivorsCuc()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var survivor = await CreateCustomerAsync(manager, city.CityId, classification.Id, "Quien Queda", "900.222.222-2");
        var merged = await CreateCustomerAsync(manager, city.CityId, classification.Id, "El Fusionado", "830.111.111-1");
        await MarkMergedAsync(database.GetConnectionString(), merged.Id, survivor.Id);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: merged.Cuc,
                    Name: "Nombre Nuevo",
                    IdentificationType: merged.IdentificationType,
                    IdentificationNumber: merged.IdentificationNumber,
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name),
                new ExcelRowInput(
                    Cuc: "CLI08999999",
                    IdentificationNumber: "900.777.777-7",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("failed", body.GetProperty("status").GetString());
        var errors = body.GetProperty("errors").EnumerateArray().ToList();
        var mergedRow = Assert.Single(errors, error => error.GetProperty("rowNumber").GetInt32() == 2);
        Assert.Equal("customers.import.row.customer_merged", mergedRow.GetProperty("code").GetString());
        Assert.Equal("Cuc", mergedRow.GetProperty("field").GetString());
        Assert.Equal($"The customer with that Cuc was merged into {survivor.Cuc}.", mergedRow.GetProperty("message").GetString());
        Assert.Equal(survivor.Cuc, mergedRow.GetProperty("mergedIntoCuc").GetString());
        var otherRow = Assert.Single(errors, error => error.GetProperty("rowNumber").GetInt32() == 3);
        Assert.Equal("customers.import.row.cuc_not_found", otherRow.GetProperty("code").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, otherRow.GetProperty("mergedIntoCuc").ValueKind);

        // El fusionado no se tocó.
        Assert.Equal("El Fusionado", (await GetAsync(manager, merged.Id)).Name);
    }

    // Revisión final #4 (ruling de FC-08): con el CUC de un fusionado, `customer_merged` le gana a `identification_taken`
    // aunque el documento de la fila sea el del que quedó. Dice qué pasó y qué CUC usar; el otro mandaría a corregir el
    // documento, que está bien.
    [Fact]
    public async Task ARowWithTheCucOfAMergedAndTheSurvivorsDocumentStillFailsWithCustomerMerged()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var survivor = await CreateCustomerAsync(manager, city.CityId, classification.Id, "Quien Queda", "900.222.222-2");
        var merged = await CreateCustomerAsync(manager, city.CityId, classification.Id, "El Fusionado", "830.111.111-1");
        await MarkMergedAsync(database.GetConnectionString(), merged.Id, survivor.Id);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: merged.Cuc,
                    Name: "Nombre Nuevo",
                    IdentificationType: survivor.IdentificationType,
                    IdentificationNumber: survivor.IdentificationNumber,
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        var row = Assert.Single(body.GetProperty("errors").EnumerateArray());
        Assert.Equal("customers.import.row.customer_merged", row.GetProperty("code").GetString());
        Assert.Equal("Cuc", row.GetProperty("field").GetString());
        Assert.Equal(survivor.Cuc, row.GetProperty("mergedIntoCuc").GetString());
        Assert.Equal("El Fusionado", (await GetAsync(manager, merged.Id)).Name);
    }

    // La celda Direccion es opcional, como en el formulario de alta: una lista de contactos con solo nombre y
    // celular tiene que entrar. Sin calle el cliente nace sin domicilio y sin libreta (no hay fila que sembrar).
    [Fact]
    public async Task ImportRowWithoutAnAddressCreatesTheCustomerWithoutAddressOrBook()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        using var manager = CreateManager(factory);
        var here = await EnsureCityAsync(manager);
        var classification = await CreateClassificationAsync(manager);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Cliente Sin Direccion",
                    IdentificationNumber: "900.777.777-7",
                    Address: null,
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.ImportedCount);
        var customer = await ImportedCustomerAsync(client, result);
        Assert.Null(customer.Address);
        Assert.Empty(customer.Addresses);
    }

    private static readonly IReadOnlyList<string> HeadersWithTags = [.. CustomerImportColumns.Ordered, CustomerImportColumns.Tags];

    private static async Task<IReadOnlyList<TagDto>> TagsOfTenantAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<IReadOnlyList<TagDto>>($"{CustomersUrl()}/tags", TestContext.Current.CancellationToken))!;

    private static async Task<IReadOnlyList<TagDto>> TagsOfAsync(HttpClient client, Guid customerId) =>
        (await client.GetFromJsonAsync<IReadOnlyList<TagDto>>($"{CustomersUrl()}/{customerId}/tags", TestContext.Current.CancellationToken))!;

    private static async Task<TagDto> CreateTagAsync(HttpClient manager, string name)
    {
        var response = await manager.PostAsJsonAsync($"{CustomersUrl()}/tags", new { name, color = "blue" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TagDto>(TestContext.Current.CancellationToken))!;
    }

    // La celda «Etiquetas» (spec 2026-11-17) suma etiquetas al cliente. La que no existe se crea en tipo oración; la que ya existe
    // casa sin distinguir mayúsculas y conserva su nombre; y un segundo archivo agrega sin quitar lo que el cliente ya tenía.
    [Fact]
    public async Task ImportCreatesMissingTagsInSentenceCaseKeepsExistingOnesAndNeverRemoves()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        using var manager = CreateManager(factory);
        var here = await EnsureCityAsync(manager);
        var classification = await CreateClassificationAsync(manager);
        var vip = await CreateTagAsync(manager, "VIP");

        var created = await ImportAsync(
            client,
            [
                new ExcelRowInput(
                    Name: "Ana", IdentificationNumber: "900.111.111-1", Department: here.DepartmentName, City: here.CityName,
                    Classification: classification.Name, Tags: "evento MACEL; vip"),
                new ExcelRowInput(
                    Name: "Beto", IdentificationNumber: "900.222.222-2", Department: here.DepartmentName, City: here.CityName,
                    Classification: classification.Name, Tags: "Evento Macel")
            ],
            HeadersWithTags);
        Assert.Empty(created.Errors);
        Assert.Equal(2, created.ImportedCount);

        // Una sola etiqueta nueva aunque dos filas la traigan con distintas mayúsculas; la existente no se renombra.
        var tenantTags = await TagsOfTenantAsync(manager);
        Assert.Equal(["Evento macel", "VIP"], tenantTags.Select(tag => tag.Name).Order(StringComparer.Ordinal));
        Assert.Equal(vip.Id, Assert.Single(tenantTags, tag => tag.Name == "VIP").Id);

        var ana = await ImportedCustomerAsync(client, created);
        var beto = await ImportedCustomerAsync(client, created, 1);
        Assert.Equal(["Evento macel", "VIP"], (await TagsOfAsync(manager, ana.Id)).Select(tag => tag.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Evento macel"], (await TagsOfAsync(manager, beto.Id)).Select(tag => tag.Name));

        var updated = await ImportAsync(
            client,
            [
                new ExcelRowInput(
                    Cuc: ana.Cuc, Name: "Ana", IdentificationNumber: "900.111.111-1", Department: here.DepartmentName,
                    City: here.CityName, Classification: classification.Name, Tags: "Mayorista")
            ],
            HeadersWithTags);
        Assert.Empty(updated.Errors);

        Assert.Equal(
            ["Evento macel", "Mayorista", "VIP"],
            (await TagsOfAsync(manager, ana.Id)).Select(tag => tag.Name).Order(StringComparer.Ordinal));
    }

    // Una fila que dejaría al cliente con más de 20 etiquetas falla con su código y no escribe nada: ni la fila ni las etiquetas
    // nuevas que sólo ella pedía.
    [Fact]
    public async Task ARowThatWouldExceedTwentyTagsIsRejectedAndWritesNothing()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        using var manager = CreateManager(factory);
        var here = await EnsureCityAsync(manager);
        var classification = await CreateClassificationAsync(manager);

        var created = await ImportAsync(
            client,
            [
                new ExcelRowInput(
                    Name: "Ana", IdentificationNumber: "900.111.111-1", Department: here.DepartmentName, City: here.CityName,
                    Classification: classification.Name)
            ]);
        var ana = await ImportedCustomerAsync(client, created);
        var nineteen = new List<Guid>();
        for (var index = 1; index <= CustomerTagAssignment.MaxPerCustomer - 1; index++)
        {
            nineteen.Add((await CreateTagAsync(manager, $"Etiqueta {index}")).Id);
        }

        (await manager.PutAsJsonAsync($"{CustomersUrl()}/{ana.Id}/tags", new { tagIds = nineteen }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        var updated = await ImportAsync(
            client,
            [
                new ExcelRowInput(
                    Cuc: ana.Cuc, Name: "Ana renombrada", IdentificationNumber: "900.111.111-1", Department: here.DepartmentName,
                    City: here.CityName, Classification: classification.Name, Tags: "Nueva uno; Nueva dos")
            ],
            HeadersWithTags);

        Assert.Equal(0, updated.ImportedCount);
        Assert.Contains(updated.Errors, error =>
            error.RowNumber == 2 && error.Code == "customers.import.row.tag_limit_per_customer" && error.Field == nameof(ExcelCustomerRow.Tags));
        var after = await GetAsync(client, ana.Id);
        Assert.Equal("Ana", after.Name);
        Assert.Equal(CustomerTagAssignment.MaxPerCustomer - 1, (await TagsOfAsync(manager, ana.Id)).Count);
        Assert.DoesNotContain(await TagsOfTenantAsync(manager), tag => tag.Name == "Nueva uno");
    }

    // El telefono es obligatorio y el correo no. Un telefono vacio se rechaza como fila, con su
    // codigo, y no como una excepcion del dominio a mitad del archivo; la fila sin correo entra.
    [Fact]
    public async Task ImportRejectsRowsWithoutPhoneAndAcceptsRowsWithoutEmail()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        using var manager = CreateManager(factory);
        var here = await EnsureCityAsync(manager);
        var classification = await CreateClassificationAsync(manager);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Cliente Valido",
                    IdentificationNumber: "900.111.111-1",
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name),
                new ExcelRowInput(
                    Name: "Cliente Sin Telefono",
                    IdentificationNumber: "900.222.222-2",
                    Phone: null,
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name),
                new ExcelRowInput(
                    Name: "Cliente Sin Correo",
                    IdentificationNumber: "900.333.333-3",
                    Email: null,
                    Department: here.DepartmentName,
                    City: here.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("completed_with_errors", result.Status);
        Assert.Equal(2, result.ImportedCount);
        Assert.Contains(result.Errors, error =>
            error.RowNumber == 3 && error.Code == "customers.import.row.phone_required");
        Assert.DoesNotContain(result.Errors, error => error.RowNumber == 4);
    }

    [Fact]
    public async Task ImportCustomersWithMissingColumnsIsRejected()
    {
        var factory = sharedHost.Factory;
        using var client = CreateImporter(factory);

        var columnsWithoutDepartment = CustomerImportColumns.Ordered
            .Where(column => column != CustomerImportColumns.Department)
            .ToArray();
        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [new ExcelRowInput(Department: "Antioquia", City: "Medellin", Classification: "Mayorista")],
            columnsWithoutDepartment);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.import.file_invalid", body, StringComparison.Ordinal);

        var page = await ListAsync(client, string.Empty);
        Assert.Empty(page.Items);
    }

    // Tarjeta gXTzsqKn, caso 3: un archivo con más filas con datos que Customers:Import:MaxRows se rechaza antes de tocar la base: ni se
    // validan sus filas ni se crea ningún cliente. El tope viaja en el detail.
    [Fact]
    public async Task ImportOverTheRowLimitIsRejectedWith422TooManyRows()
    {
        // Host propio, fuera del pool: el tope es una opción del host, y el del pool tiene el de siempre (10 000).
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(
            database.GetConnectionString(),
            services => services.PostConfigure<CustomerImportOptions>(options => options.MaxRows = 3),
            hostedServices: false);
        using var client = CreateImporter(factory);
        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [.. Enumerable.Range(1, 4).Select(index => new ExcelRowInput(Name: $"Cliente {index}", IdentificationNumber: $"90011100{index}"))]);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{CustomersUrl()}/import") { Content = upload };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Customers_import_excede_filas_devuelve_422.json", request, new { archivo = "clientes.xlsx", filas = 4 }, response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.import.too_many_rows", body, StringComparison.Ordinal);
        Assert.Contains("3", body, StringComparison.Ordinal);
        var page = await ListAsync(client, string.Empty);
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task ImportCustomersWithNoDataRowsIsRejected()
    {
        var factory = sharedHost.Factory;
        using var client = CreateImporter(factory);

        using var upload = BuildExcelUpload("clientes.xlsx", []);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.import.file_empty_data", body, StringComparison.Ordinal);

        var page = await ListAsync(client, string.Empty);
        Assert.Empty(page.Items);
    }

    [Theory]
    [InlineData("clientes.csv")]
    [InlineData("clientes.pdf")]
    [InlineData("clientes")]
    public async Task ImportRejectsAFileThatIsNotExcel(string fileName)
    {
        var factory = sharedHost.Factory;
        using var client = CreateImporter(factory);

        using var upload = GarbageUpload(fileName);
        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("customers.import.file_type_invalid", body, StringComparison.Ordinal);
    }

    // El permiso de importar es propio y **no** lo cubre `manage`: mil clientes de una vez no es la
    // misma autoridad que editar uno, y el gate CLI-00 pide mapearlo por separado.
    [Fact]
    public async Task ImportWithOnlyTheManagePermissionIsForbidden()
    {
        var factory = sharedHost.Factory;
        using var client = CreateManager(factory);

        using var upload = GarbageUpload("clientes.xlsx");
        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Fase 6: la plantilla trae exactamente las once columnas esperadas, en el orden del
    /// contrato — se parsea de vuelta con ClosedXML, no alcanza con comprobar el content-type.
    /// </summary>
    [Fact]
    public async Task DownloadTemplateReturnsAnExcelWithTheExpectedColumns()
    {
        var factory = sharedHost.Factory;
        using var client = CreateImporter(factory);

        var response = await client.GetAsync(
            $"{CustomersUrl()}/import/template", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            response.Content.Headers.ContentType?.MediaType);

        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheets.First();
        var headerRow = sheet.Row(1);
        var lastColumn = headerRow.LastCellUsed()!.Address.ColumnNumber;
        var headers = Enumerable.Range(1, lastColumn)
            .Select(column => headerRow.Cell(column).GetString())
            .ToArray();

        // Las trece de siempre y, al final, «Empresa» (spec 2026-11-10 §4.8).
        Assert.Equal([.. CustomerImportColumns.Ordered, .. CustomerImportColumns.Optional], headers);
    }

    private static readonly string[] HeadersWithCompany = [.. CustomerImportColumns.Ordered, .. CustomerImportColumns.Optional];

    // G5: el importador lee por cabecera y exige las trece; «Empresa» es opcional. Un archivo de antes de la columna sigue siendo
    // válido y se lee como «sin empresa».
    [Fact]
    public async Task AFileWithoutTheCompanyColumnIsStillValid()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Sin Empresa",
                    IdentificationNumber: "900.111.111-1",
                    Department: city.DepartmentName,
                    City: city.CityName)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("completed", body.GetProperty("status").GetString());
        Assert.Equal(1, body.GetProperty("importedCount").GetInt32());
    }

    // Spec 2026-11-10 §4.8: la empresa puede venir en el mismo archivo y se nombra por su número de documento; la fila que la
    // nombra queda vinculada.
    [Fact]
    public async Task ImportingLinksContactsToTheirCompany()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Ana Contacto",
                    IdentificationType: "CC",
                    IdentificationNumber: "1020304050",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Company: "900.111.111-1"),
                new ExcelRowInput(
                    Name: "Verde Empresa S.A.S.",
                    IdentificationNumber: "900.111.111-1",
                    Department: city.DepartmentName,
                    City: city.CityName)
            ],
            HeadersWithCompany);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("completed", result.Status);
        var page = await ListAsync(manager, "?contacts=include&pageSize=50");
        var company = Assert.Single(page.Items, item => item.Name == "Verde Empresa S.A.S.");
        var contact = await GetAsync(manager, Assert.Single(page.Items, item => item.Name == "Ana Contacto").Id);
        Assert.NotNull(contact.Company);
        Assert.Equal(company.Id, contact.Company.Id);
    }

    // G6 + A22: el error de la columna trae el campo `companyIdentificationNumber` y la fila tal como vino, para que el modal la
    // reenvíe; la fila no se escribe.
    [Fact]
    public async Task ACompanyErrorComesBackWithFieldAndRowData()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Ana Contacto",
                    IdentificationType: "CC",
                    IdentificationNumber: "1020304050",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Company: "999999999")
            ],
            HeadersWithCompany);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("failed", body.GetProperty("status").GetString());
        var error = Assert.Single(body.GetProperty("errors").EnumerateArray());
        Assert.Equal("customers.import.row.company_not_found", error.GetProperty("code").GetString());
        Assert.Equal("companyIdentificationNumber", error.GetProperty("field").GetString());
        Assert.Equal("999999999", error.GetProperty("rowData").GetProperty("companyIdentificationNumber").GetString());
    }

    // Mismo permiso que /import: descargar la plantilla es parte del mismo flujo de carga masiva.
    [Fact]
    public async Task DownloadTemplateWithOnlyTheManagePermissionIsForbidden()
    {
        var factory = sharedHost.Factory;
        using var client = CreateManager(factory);

        var response = await client.GetAsync(
            $"{CustomersUrl()}/import/template", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// El modal de errores del frontend reenvia acá las filas que fallaron (tal cual las recibió
    /// de <c>/import</c>) para bajarlas en un Excel nuevo, ya cargado — mismo criterio de prueba
    /// que <see cref="DownloadTemplateReturnsAnExcelWithTheExpectedColumns"/>: se vuelve a parsear
    /// con ClosedXML, no alcanza con el content-type.
    /// </summary>
    [Fact]
    public async Task ExportFailedRowsReturnsAnExcelWithTheGivenRowsLoaded()
    {
        var factory = sharedHost.Factory;
        using var client = CreateImporter(factory);
        var rowData = new CustomerImportRowData(
            null,
            "Cliente A Corregir",
            null,
            "NIT",
            "900.999.999-9",
            null,
            null,
            null,
            "Antioquia",
            "Ciudad Que No Existe",
            "Clasificacion Que No Existe",
            null,
            null,
            null);

        var response = await client.PostAsJsonAsync(
            $"{CustomersUrl()}/import/failed-rows",
            new ExportFailedCustomerRowsRequest([rowData]),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            response.Content.Headers.ContentType?.MediaType);

        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheets.First();
        // La columna se ubica por su cabecera, no por un numero fijo: una columna nueva en el
        // contrato corre las posiciones y el numero fijo termina leyendo la celda de al lado.
        static int ColumnOf(string header) => CustomerImportColumns.Ordered.ToList().IndexOf(header) + 1;
        Assert.Equal("Cliente A Corregir", sheet.Cell(2, ColumnOf(CustomerImportColumns.Name)).GetString());
        Assert.Equal(
            "900.999.999-9",
            sheet.Cell(2, ColumnOf(CustomerImportColumns.IdentificationNumber)).GetString());
        Assert.Equal(
            "Ciudad Que No Existe",
            sheet.Cell(2, ColumnOf(CustomerImportColumns.City)).GetString());
    }

    [Fact]
    public async Task ExportFailedRowsWithNoRowsIsRejected()
    {
        var factory = sharedHost.Factory;
        using var client = CreateImporter(factory);

        var response = await client.PostAsJsonAsync(
            $"{CustomersUrl()}/import/failed-rows",
            new ExportFailedCustomerRowsRequest([]),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.import.export_empty", body, StringComparison.Ordinal);
    }

    // Mismo permiso que /import y que la plantilla vacia.
    [Fact]
    public async Task ExportFailedRowsWithOnlyTheManagePermissionIsForbidden()
    {
        var factory = sharedHost.Factory;
        using var client = CreateManager(factory);
        var rowData = new CustomerImportRowData(
            null, "Cliente", null, "NIT", "900.000.000-0", null, null, null, "Antioquia",
            "Medellin", "X", null, null, null);

        var response = await client.PostAsJsonAsync(
            $"{CustomersUrl()}/import/failed-rows",
            new ExportFailedCustomerRowsRequest([rowData]),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // D-C8 (spec 2026-10-26): la importación por Excel resuelve la ciudad con el mismo emparejamiento que Shopify,
    // así que un sinónimo confirmado también vale acá. El sinónimo va por SQL: la pantalla del operador es de otro slice.
    [Fact]
    public async Task ImportMatchesACitySynonym()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var classification = await CreateClassificationAsync(manager);
        Guid caliId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var geography = scope.ServiceProvider.GetRequiredService<GeographyDbContext>();
            var cali = await geography.Cities.SingleAsync(
                city => city.DivipolaCode == "76001", TestContext.Current.CancellationToken);
            caliId = cali.Id.Value;
            var operatorId = Guid.Parse("01900000-0000-7000-8000-0000000000aa");
            var now = DateTimeOffset.UtcNow;
            await geography.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO geography.city_synonyms
                    (id, department_id, normalized_text, display_text, city_id, created_by, created_at, updated_by, updated_at, version)
                VALUES ({Guid.CreateVersion7()}, {cali.DepartmentId.Value}, 'CALLI', 'Calli', {caliId},
                        {operatorId}, {now}, {operatorId}, {now}, 1)
                """,
                TestContext.Current.CancellationToken);
        }

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Name: "Verde Esencial S.A.S.",
                    IdentificationType: "NIT",
                    IdentificationNumber: "900.111.111-1",
                    Department: "Valle del Cauca",
                    City: "Calli",
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(0, result.ErrorCount);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.ImportedCount);
        var page = await ListAsync(client, string.Empty);
        var customer = Assert.Single(page.Items);
        Assert.Equal(caliId, customer.City?.Id);
    }

    // Spec 2026-10-26: la planilla no trae tipo de persona, así que reimportar a un cliente que ya lo tiene no lo borra.
    private static async Task<CustomerResponse> CreateCustomerWithPersonTypeAsync(
        HttpClient manager, Guid cityId, Guid classificationId, string personType, string identificationType,
        string identificationNumber)
    {
        var response = await manager.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Cliente Con Tipo",
                identificationType,
                identificationNumber,
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId,
                classificationId,
                vatSurplus = false,
                personType
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return customer;
    }

    [Fact]
    public async Task ImportingAJuridicaCustomerWithANitKeepsItsPersonType()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var existing = await CreateCustomerWithPersonTypeAsync(
            manager, city.CityId, classification.Id, "Juridica", "NIT", "900.123.456-1");

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: existing.Cuc,
                    Name: "Nombre Actualizado",
                    IdentificationType: "NIT",
                    IdentificationNumber: existing.IdentificationNumber,
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal("Juridica", (await GetAsync(client, existing.Id)).PersonType);
    }

    [Fact]
    public async Task ImportingAJuridicaCustomerWithACcIsARowErrorAndTheRestImports()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var juridica = await CreateCustomerWithPersonTypeAsync(
            manager, city.CityId, classification.Id, "Juridica", "NIT", "900.123.456-1");

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: juridica.Cuc,
                    Name: juridica.Name,
                    IdentificationType: "CC",
                    IdentificationNumber: "1020304050",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name),
                new ExcelRowInput(
                    Name: "Otro Cliente",
                    IdentificationType: "CC",
                    IdentificationNumber: "1098765432",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        var error = Assert.Single(result.Errors);
        Assert.Equal("customers.import.row.person_type_requires_nit", error.Code);
        Assert.Equal("IdentificationType", error.Field);
        Assert.Equal(1, result.ImportedCount);

        var unchanged = await GetAsync(client, juridica.Id);
        Assert.Equal("NIT", unchanged.IdentificationType);
        Assert.Equal("Juridica", unchanged.PersonType);
    }

    // Tarjeta 854: lo que el dominio rechazaría sale como error de su fila, con 202, y las demás se importan.
    [Fact]
    public async Task RowsTheDomainWouldRejectAreRowErrorsAndTheRestImports()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var creation = await manager.PostAsJsonAsync(
            CustomersUrl(), NewForeignCustomerBody(classification.Id), TestContext.Current.CancellationToken);
        creation.EnsureSuccessStatusCode();
        var foreign = await creation.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(foreign);

        var result = await ImportAsync(client,
        [
            new ExcelRowInput(
                Name: "Razon Larga", BusinessName: new string('a', 161), IdentificationNumber: "900.111.111-1",
                Phone: "3001110001", Department: city.DepartmentName, City: city.CityName),
            new ExcelRowInput(
                Name: "Correo Corto", Email: "a@b", IdentificationNumber: "900.222.222-2", Phone: "3001110002",
                Department: city.DepartmentName, City: city.CityName),
            new ExcelRowInput(
                Cuc: foreign.Cuc, Name: foreign.Name, IdentificationType: "CC", IdentificationNumber: "1020304050",
                Phone: "3001110003"),
            new ExcelRowInput(
                Name: "Cliente Bueno", IdentificationNumber: "900.333.333-3", Phone: "3001110004",
                Department: city.DepartmentName, City: city.CityName),
        ]);

        Assert.Equal("completed_with_errors", result.Status);
        Assert.Equal(
            [
                (2, "customers.import.row.business_name_too_long"),
                (3, "customers.import.row.email_invalid"),
                (4, "customers.import.row.identification_type_invalid"),
            ],
            result.Errors.Select(error => (error.RowNumber, error.Code)));
        var page = await ListAsync(client, string.Empty);
        Assert.Equal(["Cliente Bueno", foreign.Name], page.Items.Select(item => item.Name).Order(StringComparer.Ordinal));
        Assert.Equal("NIF", (await GetAsync(client, foreign.Id)).IdentificationType);
    }

    [Fact]
    public async Task ImportingANaturalCustomerKeepsNatural()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var existing = await CreateCustomerWithPersonTypeAsync(
            manager, city.CityId, classification.Id, "Natural", "CC", "1020304050");

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Cuc: existing.Cuc,
                    Name: "Nombre Actualizado",
                    IdentificationType: "CC",
                    IdentificationNumber: "1020304050",
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Empty(result.Errors);
        Assert.Equal("Natural", (await GetAsync(client, existing.Id)).PersonType);
    }

    // OnCustomerSave exige el tipo al guardar a mano; el Excel no lo trae y no se bloquea (spec 2026-10-26 § Decisiones menores).
    // El requisito se fija por SQL porque el endpoint de ajustes lo trae la Fase 2.
    [Fact]
    public async Task ImportIgnoresOnCustomerSave()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tenancy = scope.ServiceProvider.GetRequiredService<Modules.Tenancy.Infrastructure.Persistence.TenancyDbContext>();
            var id = Guid.Parse(TenantId);
            await tenancy.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE tenancy.tenants SET person_type_requirement = 'OnCustomerSave' WHERE id = {id}",
                TestContext.Current.CancellationToken);
        }

        using var upload = BuildExcelUpload(
            "clientes.xlsx",
            [
                new ExcelRowInput(
                    Department: city.DepartmentName,
                    City: city.CityName,
                    Classification: classification.Name)
            ]);

        var response = await PostImportAsync(client, upload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.ImportedCount);
    }

    // Spec impuestos por tipo §7.4 (D20): una columna por tipo de retencion, con el nombre de la tasa.
    private static async Task<ImportCustomersResponse> ImportAsync(
        HttpClient client, IReadOnlyList<ExcelRowInput> rows, IReadOnlyList<string>? headers = null)
    {
        using var upload = BuildExcelUpload("clientes.xlsx", rows, headers);
        var response = await PostImportAsync(client, upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportCustomersResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        return result;
    }

    private static async Task<CustomerResponse> ImportedCustomerAsync(
        HttpClient client, ImportCustomersResponse result, int index = 0) =>
        await GetAsync(client, (await ListAsync(client, string.Empty)).Items
            .Single(item => item.Cuc == result.Imported[index].Cuc).Id);

    [Fact]
    public async Task ImportAssignsRatesByNamePerType()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var retefuente = await InsertTaxRateAsync(database.GetConnectionString(), "Retefuente servicios", "Retefuente", 4m);

        // Sin importar mayusculas, como FindByNameAsync.
        var result = await ImportAsync(client,
        [
            new ExcelRowInput(
                Department: city.DepartmentName, City: city.CityName,
                Retefuente: "RETEFUENTE SERVICIOS")
        ]);

        Assert.Empty(result.Errors);
        var customer = await ImportedCustomerAsync(client, result);
        Assert.Equal([retefuente], customer.WithholdingTaxRates.Select(rate => rate.Id));
        Assert.True(customer.WithRetention);
    }

    // Spec ReteICA por empresa §7.4 (A3): la plantilla ya no trae «ReteICA», y un archivo sin ella importa como siempre.
    [Fact]
    public async Task ImportWithoutReteIcaColumnWorks()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var retefuente = await InsertTaxRateAsync(database.GetConnectionString(), "Retefuente servicios", "Retefuente", 4m);

        Assert.DoesNotContain("ReteICA", CustomerImportColumns.Ordered);
        var result = await ImportAsync(client,
        [
            new ExcelRowInput(Department: city.DepartmentName, City: city.CityName, Retefuente: "Retefuente servicios")
        ]);

        Assert.Empty(result.Errors);
        Assert.Equal(retefuente, Assert.Single((await ImportedCustomerAsync(client, result)).WithholdingTaxRates).Id);
    }

    // Un archivo con la columna «ReteICA» (sólo pudo salir de un develop local) se lee ignorándola, como «Con Retencion»:
    // ni asigna la tasa municipal ni la reporta como error de la fila.
    [Fact]
    public async Task OldFileWithReteIcaColumnIsImportedIgnoringIt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        await InsertTaxRateAsync(database.GetConnectionString(), "ReteICA Medellin", "ReteICA", 0.966m);
        string[] oldHeaders = [.. CustomerImportColumns.Ordered, "ReteICA"];

        var result = await ImportAsync(
            client,
            [new ExcelRowInput(Department: city.DepartmentName, City: city.CityName, ReteIca: "ReteICA Medellin")],
            oldHeaders);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.ImportedCount);
        Assert.Empty((await ImportedCustomerAsync(client, result)).WithholdingTaxRates);
    }

    [Theory]
    [InlineData("IVA 19")]
    [InlineData("Retefuente que no existe")]
    public async Task UnknownOrWrongTypeNameIsARowError(string cell)
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        await InsertTaxRateAsync(database.GetConnectionString(), "IVA 19", "IVA", 19m);
        await InsertTaxRateAsync(database.GetConnectionString(), "Retefuente servicios", "Retefuente", 4m);

        var result = await ImportAsync(client,
        [
            new ExcelRowInput(
                IdentificationNumber: "900.111.111-1", Department: city.DepartmentName, City: city.CityName,
                Retefuente: cell),
            new ExcelRowInput(
                Name: "Sin Retencion", IdentificationNumber: "900.222.222-2",
                Department: city.DepartmentName, City: city.CityName)
        ]);

        var error = Assert.Single(result.Errors);
        Assert.Equal(2, error.RowNumber);
        Assert.Equal("customers.customer.withholding_tax_rate_invalid", error.Code);
        Assert.Equal("Retefuente", error.Field);
        Assert.Equal(1, result.ImportedCount);
    }

    [Fact]
    public async Task AnInactiveRateIsARowError()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        await InsertTaxRateAsync(database.GetConnectionString(), "Retefuente vieja", "Retefuente", 1m, isActive: false);

        var result = await ImportAsync(client,
        [
            new ExcelRowInput(Department: city.DepartmentName, City: city.CityName, Retefuente: "Retefuente vieja")
        ]);

        var error = Assert.Single(result.Errors);
        Assert.Equal("customers.customer.withholding_tax_rate_invalid", error.Code);
        Assert.Equal("Retefuente", error.Field);
        Assert.Equal(0, result.ImportedCount);
    }

    [Fact]
    public async Task EmptyCellMeansNoRate()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        await InsertTaxRateAsync(database.GetConnectionString(), "Retefuente servicios", "Retefuente", 4m);

        var created = await ImportAsync(client,
        [
            new ExcelRowInput(
                Department: city.DepartmentName, City: city.CityName, Classification: classification.Name,
                Retefuente: "Retefuente servicios")
        ]);
        var customer = await ImportedCustomerAsync(client, created);
        Assert.Single(customer.WithholdingTaxRates);

        // Reimportar la misma ficha con las celdas vacias le quita la tasa: vacia = sin tasa.
        var updated = await ImportAsync(client,
        [
            new ExcelRowInput(
                Cuc: customer.Cuc, Department: city.DepartmentName, City: city.CityName,
                Classification: classification.Name)
        ]);

        Assert.Empty(updated.Errors);
        Assert.Empty((await GetAsync(client, customer.Id)).WithholdingTaxRates);
    }

    [Fact]
    public async Task ImportUpdateAddsRateToExistingCustomer()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var rate = await InsertTaxRateAsync(database.GetConnectionString(), "Retefuente servicios", "Retefuente", 4m);
        var created = await ImportAsync(client,
        [
            new ExcelRowInput(Department: city.DepartmentName, City: city.CityName, Classification: classification.Name)
        ]);
        var customer = await ImportedCustomerAsync(client, created);
        Assert.Empty(customer.WithholdingTaxRates);

        var updated = await ImportAsync(client,
        [
            new ExcelRowInput(
                Cuc: customer.Cuc, Department: city.DepartmentName, City: city.CityName,
                Classification: classification.Name, Retefuente: "Retefuente servicios")
        ]);

        Assert.Empty(updated.Errors);
        Assert.Equal(rate, Assert.Single((await GetAsync(client, customer.Id)).WithholdingTaxRates).Id);
    }

    [Fact]
    public async Task OldFileWithConRetencionIsReadIgnoringIt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var manager = CreateManager(factory);
        using var client = CreateImporter(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(manager);
        var retefuente = await InsertTaxRateAsync(database.GetConnectionString(), "Retefuente servicios", "Retefuente", 4m);
        string[] oldHeaders =
        [
            .. CustomerImportColumns.Ordered.Where(column =>
                column is not "Retefuente" and not "ReteICA"),
            "Con Retencion"
        ];

        // Un archivo viejo no trae las columnas por tipo: crea sin tasas y, al actualizar, conserva las que ya tiene.
        var created = await ImportAsync(
            client,
            [
                new ExcelRowInput(
                    Department: city.DepartmentName, City: city.CityName, Classification: classification.Name,
                    LegacyWithRetention: "Si")
            ],
            oldHeaders);
        Assert.Empty(created.Errors);
        var customer = await ImportedCustomerAsync(client, created);
        Assert.Empty(customer.WithholdingTaxRates);

        (await PutCustomerAsync(manager, customer.Id, new
            {
                name = customer.Name,
                identificationType = customer.IdentificationType,
                identificationNumber = customer.IdentificationNumber,
                phone = customer.Phone,
                email = customer.Email,
                address = customer.Address,
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                vatSurplus = false,
                withholdingTaxRateIds = new[] { retefuente }
            })).EnsureSuccessStatusCode();

        var updated = await ImportAsync(
            client,
            [
                new ExcelRowInput(
                    Cuc: customer.Cuc, Department: city.DepartmentName, City: city.CityName,
                    Classification: classification.Name, LegacyWithRetention: "No")
            ],
            oldHeaders);

        Assert.Empty(updated.Errors);
        Assert.Equal(retefuente, Assert.Single((await GetAsync(client, customer.Id)).WithholdingTaxRates).Id);
    }

    // ImportCustomers rechaza archivos de más de 10 MB (ImportCustomers.MaxSizeInBytes, privada) después de que
    // el formulario se bufferizó entero, así que la ruta lleva su propio límite de cuerpo: el límite del handler
    // + 1 MB de margen del formulario. Kestrel convierte el metadata en el límite real; el servidor de pruebas en
    // memoria no lo aplica, así que se asevera sobre el metadata.
    [Fact]
    public void TheImportRouteCarriesARequestSizeLimit()
    {
        const long HandlerMaxBytes = 10 * 1024 * 1024; // ImportCustomers.MaxSizeInBytes

        var limits = sharedHost.Factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.EndsWith("/customers/import", StringComparison.Ordinal) == true
                && endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true)
            .Select(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>())
            .ToList();

        var limit = Assert.Single(limits);
        Assert.NotNull(limit);
        Assert.True(limit.MaxRequestBodySize > HandlerMaxBytes);
        Assert.True(limit.MaxRequestBodySize <= 2 * HandlerMaxBytes);
    }
}
