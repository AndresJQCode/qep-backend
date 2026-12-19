using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Customers.Application;

namespace Modules.Customers.Api;

public static class CustomerEndpoints
{
    // El MIME oficial de .xlsx (OOXML SpreadsheetML). ClosedXML solo escribe este formato, nunca
    // el .xls binario viejo, asi que un solo tipo de contenido alcanza.
    private const string ExcelContentType =
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    // Refleja el límite del handler (ImportCustomers: 10 MB) + 1 MB de margen del formulario; el binder bufferiza el cuerpo antes del chequeo del handler.
    private const long ImportBodyMaxBytes = (10 * 1024 * 1024) + (1024 * 1024);

    public static IEndpointRouteBuilder MapCustomerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Tenant en la ruta, como catalog, storage, tenancy y companies.
        //
        // `CLI-01` declara estas rutas **sin** el tenant (`/api/v1/customers`), y ahi gana el
        // codigo: ese spec es del 2026-08-06, anterior a que `/api/v1/catalog/*` tuviera que
        // realinearse el 2026-08-15 y a que companies naciera con el tenant en la ruta el
        // 2026-08-19. Los cinco modulos construidos coinciden, y el propio gate `CLI-00` pide
        // "aislamiento de tenant revisado: rutas protegidas y sin fuga de datos" — que es lo que
        // esta forma hace explicito.
        //
        // El consumidor todavia llama `/api/v1/customers`. Alinearlo es trabajo del frontend y no
        // de este slice; hasta que ocurra, el modulo esta desconectado a proposito, no roto.
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/customers")
            .WithTags("Customers");

        group.MapGet("/", ListCustomersAsync)
            .RequireAuthorization(CustomersPermissions.CustomerRead)
            .Produces<CustomersResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // Antes de guardar: ¿quién más tiene este número? No lleva {customerId:guid}, así que no choca con la ruta de abajo.
        group.MapGet("/identification-matches", FindIdentificationMatchesAsync)
            .RequireAuthorization(CustomersPermissions.CustomerRead)
            .Produces<CustomerIdentificationMatchesResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Clientes que comparten celular o documento. Tampoco lleva {customerId:guid}.
        group.MapGet("/anomalies", ListAnomaliesAsync)
            .RequireAuthorization(CustomersPermissions.CustomerRead)
            .Produces<CustomerAnomaliesResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{customerId:guid}", GetCustomerAsync)
            .RequireAuthorization(CustomersPermissions.CustomerRead)
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Spec 2026-10-24 §3.4: qué pasaría si se fusionaran estos clientes en el de la ruta. No escribe nada.
        group.MapGet("/{customerId:guid}/merge-preview", GetCustomerMergePreviewAsync)
            .RequireAuthorization(CustomersPermissions.CustomerMerge)
            .Produces<CustomerMergePreviewResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-10-24 §3.2: la fusión de verdad. If-Match con survivor.version de la vista previa; 428 sin él.
        group.MapPost("/{customerId:guid}/merge", MergeCustomersAsync)
            .RequireAuthorization(CustomersPermissions.CustomerMerge)
            .Accepts<MergeCustomersRequest>("application/json")
            .Produces<CustomerMergeResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-11-10 §4.1: borra un lote (hasta 100) elegido en la lista. Sin If-Match: el lote no tiene una versión única.
        // Siempre 200 con las tres listas; 422 solo si la lista de ids es inválida.
        group.MapPost("/bulk-delete", BulkDeleteCustomersAsync)
            .RequireAuthorization(CustomersPermissions.CustomerDelete)
            .Accepts<BulkDeleteCustomersRequest>("application/json")
            .Produces<BulkDeleteCustomersResult>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/", CreateCustomerAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Accepts<CreateCustomerRequest>("application/json")
            .Produces<CustomerResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{customerId:guid}", UpdateCustomerAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Accepts<UpdateCustomerRequest>("application/json")
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // La libreta de direcciones como sub-recurso: cada operacion tiene su propia regla y
        // dos personas editando el mismo cliente no se pisan la lista entera.
        group.MapPost("/{customerId:guid}/addresses", AddCustomerAddressAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Accepts<CustomerAddressRequest>("application/json")
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{customerId:guid}/addresses/{addressId:guid}", UpdateCustomerAddressAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Accepts<CustomerAddressRequest>("application/json")
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/{customerId:guid}/addresses/{addressId:guid}", RemoveCustomerAddressAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost(
                "/{customerId:guid}/addresses/{addressId:guid}/principal",
                MakeCustomerAddressPrincipalAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // La libreta de perfiles de facturación (spec 2026-11-24 §3), gemela de la de direcciones: sin If-Match, y las
        // cuatro responden el cliente entero.
        group.MapPost("/{customerId:guid}/billing-profiles", AddCustomerBillingProfileAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Accepts<CustomerBillingProfileRequest>("application/json")
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{customerId:guid}/billing-profiles/{profileId:guid}", UpdateCustomerBillingProfileAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Accepts<CustomerBillingProfileRequest>("application/json")
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/{customerId:guid}/billing-profiles/{profileId:guid}", RemoveCustomerBillingProfileAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost(
                "/{customerId:guid}/billing-profiles/{profileId:guid}/principal",
                MakeCustomerBillingProfilePrincipalAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-11-10 §4.1: vincular o desvincular la empresa de un contacto. Sin If-Match: no edita la ficha, y repetir el
        // vínculo es un 200 sin cambios (ruling P10). Un solo permiso, el de administrar clientes.
        group.MapPut("/{customerId:guid}/company", SetCustomerCompanyAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Accepts<SetCustomerCompanyRequest>("application/json")
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{customerId:guid}/deactivate", DeactivateCustomerAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // La vuelta de deactivate. `CLI-01` no lo lista; existe porque sin el un cliente inactivo
        // es terminal — Update abre con EnsureActive y nada devuelve IsActive a true. Es la falta
        // que CAT-07 tuvo que corregir en producto despues. Sin permiso nuevo: reactivar es
        // administrar.
        //
        // Un cliente no se borra uno a uno: ver /bulk-delete arriba. Lo que ya se emitio (cotizaciones, pedidos,
        // prestamos, contratos de servicio) bloquea el borrado en vez de quedar huerfano, y desactivar sigue siendo
        // la salida para quien tiene historial.
        group.MapPost("/{customerId:guid}/activate", ActivateCustomerAsync)
            .RequireAuthorization(CustomersPermissions.CustomerManage)
            .Produces<CustomerResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // 202: el archivo se procesa de verdad (Fase 5) y el cuerpo lleva el detalle fila por
        // fila. 422 solo cuando el archivo es estructuralmente invalido (extension, tamano,
        // columnas faltantes, sin filas de datos) — ver ImportCustomersResponse.
        group.MapPost("/import", ImportCustomersAsync)
            .RequireAuthorization(CustomersPermissions.CustomerImport)
            .Produces<ImportCustomersResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(ImportBodyMaxBytes))
            .DisableAntiforgery();

        // Fase 6. Mismo permiso que /import: descargar la plantilla es parte del mismo flujo de
        // carga masiva, no un recurso de lectura general del modulo.
        group.MapGet("/import/template", GetCustomerImportTemplateAsync)
            .RequireAuthorization(CustomersPermissions.CustomerImport)
            .Produces(StatusCodes.Status200OK, contentType: ExcelContentType)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // El modal de errores del frontend reenvia acá las filas que fallaron (tal cual las
        // recibió de /import) para bajarlas en un Excel nuevo, más chico, listo para corregir y
        // reimportar. Mismo permiso: es el mismo flujo de carga masiva.
        group.MapPost("/import/failed-rows", ExportFailedCustomerRowsAsync)
            .RequireAuthorization(CustomersPermissions.CustomerImport)
            .Accepts<ExportFailedCustomerRowsRequest>("application/json")
            .Produces(StatusCodes.Status200OK, contentType: ExcelContentType)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // 202 y no 200 con el archivo: a diferencia de /import/template, la respuesta no lleva el
        // Excel. El archivo se sube al almacenamiento de objetos durante el request y el enlace
        // llega por correo, asi que lo que se acepta acá es la solicitud, no la descarga.
        //
        // Mismo permiso que el listado: exportar es leer el mismo padron que la grilla ya muestra.
        group.MapPost("/export", ExportCustomersAsync)
            .RequireAuthorization(CustomersPermissions.CustomerRead)
            .Produces<ExportCustomersResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> ListCustomersAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        string? name = null,
        string? identificationNumber = null,
        string? cuc = null,
        Guid[]? departmentIds = null,
        Guid[]? cityIds = null,
        int page = 1,
        int pageSize = CustomerPaging.DefaultPageSize,
        string? isComplete = null,
        string? phone = null,
        string? contacts = null)
    {
        var result = await dispatcher.QueryAsync(
            new ListCustomersQuery(
                tenantId,
                search,
                name,
                identificationNumber,
                cuc,
                departmentIds,
                cityIds,
                page,
                pageSize,
                isComplete,
                phone,
                contacts),
            cancellationToken);

        return Results.Ok(new CustomersResponse(
            result.Items.Select(ToListItem).ToArray(),
            result.Total,
            result.Page,
            result.PageSize));
    }

    private static async Task<IResult> FindIdentificationMatchesAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? number = null,
        string? type = null,
        Guid? excludeCustomerId = null) =>
        Results.Ok(await dispatcher.QueryAsync(
            new FindCustomerIdentificationMatchesQuery(tenantId, number, type, excludeCustomerId),
            cancellationToken));

    private static async Task<IResult> ListAnomaliesAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? kind = null,
        int page = 1,
        int pageSize = CustomerAnomalyPaging.DefaultPageSize) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListCustomerAnomaliesQuery(tenantId, kind, page, pageSize),
            cancellationToken));

    private static async Task<IResult> GetCustomerAsync(
        Guid tenantId,
        Guid customerId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.QueryAsync(
            new GetCustomerQuery(tenantId, customerId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> GetCustomerMergePreviewAsync(
        Guid tenantId,
        Guid customerId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        Guid[]? mergedCustomerIds = null) =>
        Results.Ok(await dispatcher.QueryAsync(
            new GetCustomerMergePreviewQuery(tenantId, customerId, mergedCustomerIds), cancellationToken));

    private static async Task<IResult> BulkDeleteCustomersAsync(
        Guid tenantId,
        BulkDeleteCustomersRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new BulkDeleteCustomersCommand(tenantId, request.CustomerIds ?? []), cancellationToken));

    private static async Task<IResult> MergeCustomersAsync(
        Guid tenantId,
        Guid customerId,
        MergeCustomersRequest request,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var expectedVersion = RequireVersion(httpContext);
        var result = await dispatcher.SendAsync(
            new MergeCustomersCommand(tenantId, customerId, request.MergedCustomerIds, expectedVersion), cancellationToken);
        var survivor = result.Survivor;

        return Results.Ok(new CustomerMergeResponse(
            survivor.Id,
            survivor.Cuc,
            survivor.Name,
            survivor.BusinessName,
            survivor.IdentificationType,
            survivor.IdentificationNumber,
            survivor.Phone,
            survivor.Email,
            survivor.Address,
            survivor.Country,
            survivor.City,
            survivor.Department,
            survivor.CityName,
            survivor.Classification,
            survivor.Addresses,
            survivor.WithRetention,
            survivor.VatSurplus,
            survivor.IsActive,
            survivor.CreatedAt,
            survivor.UpdatedAt,
            survivor.IsComplete,
            survivor.Tags,
            survivor.MarketingConsent,
            survivor.MergedInto,
            survivor.PersonType,
            survivor.Company,
            survivor.Contacts ?? [],
            survivor.ContactCount,
            result.DroppedTags,
            survivor.WithholdingTaxRates,
            survivor.WithholdingAgentCities,
            survivor.Region,
            survivor.BillingProfiles,
            survivor.RegionName,
            survivor.Version));
    }

    private static async Task<IResult> CreateCustomerAsync(
        Guid tenantId,
        CreateCustomerRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new CreateCustomerCommand(
                tenantId,
                request.Name,
                request.BusinessName,
                request.IdentificationType,
                request.IdentificationNumber,
                request.Phone,
                request.Email,
                request.Address,
                request.Country,
                request.CityId,
                request.CityName,
                request.ClassificationId,
                request.VatSurplus,
                request.PersonType,
                request.WithholdingTaxRateIds,
                request.WithholdingAgentCities,
                CompanyId: request.CompanyId,
                RegionId: request.RegionId,
                RegionName: request.RegionName,
                BillingProfiles: request.BillingProfiles?.Select(profile => new NewCustomerBillingProfile(
                    profile.Name,
                    profile.PersonType,
                    profile.IdentificationType,
                    profile.IdentificationNumber,
                    profile.Phone,
                    profile.Email,
                    profile.Address,
                    profile.Country,
                    profile.CityId,
                    profile.CityName,
                    profile.RegionId,
                    profile.WithholdingTaxRateIds,
                    profile.VatSurplus,
                    profile.IsPrincipal,
                    profile.RegionName)).ToList()),
            cancellationToken);

        return Results.Created(
            $"/api/v1/tenants/{tenantId}/customers/{customer.Id}",
            ToResponse(customer));
    }

    private static async Task<IResult> UpdateCustomerAsync(
        Guid tenantId,
        Guid customerId,
        UpdateCustomerRequest request,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        // El If-Match es obligatorio: sin él, la última escritura gana (tarjeta gXTzsqKn). El 428 y el 412 los arma el manejador central.
        var expectedVersion = RequireVersion(httpContext);
        var customer = await dispatcher.SendAsync(
            new UpdateCustomerCommand(
                tenantId,
                customerId,
                request.Name,
                request.BusinessName,
                request.IdentificationType,
                request.IdentificationNumber,
                request.Phone,
                request.Email,
                request.Address,
                request.Country,
                request.CityId,
                request.CityName,
                request.ClassificationId,
                request.VatSurplus,
                expectedVersion,
                request.PersonType,
                request.WithholdingTaxRateIds,
                request.WithholdingAgentCities,
                request.RegionId,
                request.RegionName),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{customer.Version}\"";
        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> SetCustomerCompanyAsync(
        Guid tenantId,
        Guid customerId,
        SetCustomerCompanyRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new SetCustomerCompanyCommand(tenantId, customerId, request.CompanyId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> DeactivateCustomerAsync(
        Guid tenantId,
        Guid customerId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new DeactivateCustomerCommand(tenantId, customerId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> ActivateCustomerAsync(
        Guid tenantId,
        Guid customerId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new ActivateCustomerCommand(tenantId, customerId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> ImportCustomersAsync(
        Guid tenantId,
        IFormFile file,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        // A diferencia del slice original (`CLI-01`), el contenido si se lee: el handler lo
        // consume por completo antes de que este metodo devuelva el resultado, asi que el stream
        // sigue vivo durante toda la llamada.
        await using var content = file.OpenReadStream();
        var result = await dispatcher.SendAsync(
            new ImportCustomersCommand(tenantId, file.FileName, file.Length, content),
            cancellationToken);

        return Results.Accepted(value: result);
    }

    private static async Task<IResult> GetCustomerImportTemplateAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var template = await dispatcher.QueryAsync(
            new GetCustomerImportTemplateQuery(tenantId), cancellationToken);

        return Results.File(template.Content, ExcelContentType, template.FileName);
    }

    private static async Task<IResult> ExportFailedCustomerRowsAsync(
        Guid tenantId,
        ExportFailedCustomerRowsRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var file = await dispatcher.QueryAsync(
            new ExportFailedCustomerRowsQuery(tenantId, request.Rows), cancellationToken);

        return Results.File(file.Content, ExcelContentType, file.FileName);
    }

    // Los filtros son los mismos que el listado y viajan por query string, no en el cuerpo: es un
    // POST porque tiene efecto (sube un archivo, encola un correo), no porque lleve datos.
    private static async Task<IResult> ExportCustomersAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        string? name = null,
        string? identificationNumber = null,
        string? cuc = null,
        string? phone = null,
        string? contacts = null)
    {
        var result = await dispatcher.SendAsync(
            new ExportCustomersCommand(tenantId, search, name, identificationNumber, cuc, phone, contacts),
            cancellationToken);

        return Results.Accepted(value: new ExportCustomersResponse(
            result.FileId, result.FileName, result.CustomerCount, result.ExpiresAt));
    }

    private static async Task<IResult> AddCustomerAddressAsync(
        Guid tenantId,
        Guid customerId,
        CustomerAddressRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new AddCustomerAddressCommand(
                tenantId,
                customerId,
                request.Name,
                request.Address,
                request.CityId,
                request.Phone,
                request.IsPrincipal,
                request.Country,
                request.CityName,
                request.RegionId,
                request.RegionName), cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> UpdateCustomerAddressAsync(
        Guid tenantId,
        Guid customerId,
        Guid addressId,
        CustomerAddressRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new UpdateCustomerAddressCommand(
                tenantId,
                customerId,
                addressId,
                request.Name,
                request.Address,
                request.CityId,
                request.Phone,
                request.IsPrincipal,
                request.Country,
                request.CityName,
                request.RegionId,
                request.RegionName), cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> RemoveCustomerAddressAsync(
        Guid tenantId,
        Guid customerId,
        Guid addressId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new RemoveCustomerAddressCommand(tenantId, customerId, addressId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> MakeCustomerAddressPrincipalAsync(
        Guid tenantId,
        Guid customerId,
        Guid addressId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new MakeCustomerAddressPrincipalCommand(tenantId, customerId, addressId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> AddCustomerBillingProfileAsync(
        Guid tenantId,
        Guid customerId,
        CustomerBillingProfileRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new AddCustomerBillingProfileCommand(
                tenantId,
                customerId,
                request.Name,
                request.PersonType,
                request.IdentificationType,
                request.IdentificationNumber,
                request.Phone,
                request.Email,
                request.Address,
                request.Country,
                request.CityId,
                request.CityName,
                request.RegionId,
                request.WithholdingTaxRateIds,
                request.VatSurplus,
                request.IsPrincipal,
                request.RegionName), cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> UpdateCustomerBillingProfileAsync(
        Guid tenantId,
        Guid customerId,
        Guid profileId,
        CustomerBillingProfileRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new UpdateCustomerBillingProfileCommand(
                tenantId,
                customerId,
                profileId,
                request.Name,
                request.PersonType,
                request.IdentificationType,
                request.IdentificationNumber,
                request.Phone,
                request.Email,
                request.Address,
                request.Country,
                request.CityId,
                request.CityName,
                request.RegionId,
                request.WithholdingTaxRateIds,
                request.VatSurplus,
                request.IsPrincipal,
                request.RegionName), cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> RemoveCustomerBillingProfileAsync(
        Guid tenantId,
        Guid customerId,
        Guid profileId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new RemoveCustomerBillingProfileCommand(tenantId, customerId, profileId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    private static async Task<IResult> MakeCustomerBillingProfilePrincipalAsync(
        Guid tenantId,
        Guid customerId,
        Guid profileId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var customer = await dispatcher.SendAsync(
            new MakeCustomerBillingProfilePrincipalCommand(tenantId, customerId, profileId),
            cancellationToken);

        return Results.Ok(ToResponse(customer));
    }

    /// <summary>
    /// La versión de <c>If-Match</c>; sin ella, 428 <c>precondition.if_match_required</c>. Es copia literal de las privadas de
    /// <c>ShopifyEndpoints</c> e <c>IntegrationsEndpoints</c> y de la pública de <c>Modules.Tenancy.Api/IfMatchHeader.cs</c>:
    /// Customers.Api no referencia esos módulos, y subir un helper compartido queda fuera de este slice (ruling B5). Si
    /// cambias cómo se lee el header, cambia las cuatro.
    /// </summary>
    private static long RequireVersion(HttpContext httpContext) =>
        TryParseVersion(httpContext.Request.Headers.IfMatch, out var version)
            ? version
            : throw new PreconditionRequiredException(
                "precondition.if_match_required",
                "A valid If-Match header containing the loaded customer version is required.");

    // Acepta lo que la SPA ya manda en el resto del repo: "7" y también el débil W/"7".
    private static bool TryParseVersion(string? etag, out long version)
    {
        version = 0;
        if (string.IsNullOrWhiteSpace(etag))
        {
            return false;
        }

        var normalized = etag.Trim();
        if (normalized.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..].Trim();
        }

        normalized = normalized.Trim('"');
        return long.TryParse(normalized, out version) && version > 0;
    }

    private static CustomerResponse ToResponse(CustomerDto customer) => new(
        customer.Id,
        customer.Cuc,
        customer.Name,
        customer.BusinessName,
        customer.IdentificationType,
        customer.IdentificationNumber,
        customer.Phone,
        customer.Email,
        customer.Address,
        customer.Country,
        customer.City,
        customer.Department,
        customer.CityName,
        customer.Classification,
        customer.Addresses,
        customer.WithRetention,
        customer.VatSurplus,
        customer.IsActive,
        customer.CreatedAt,
        customer.UpdatedAt,
        customer.IsComplete,
        customer.Tags,
        customer.MarketingConsent,
        customer.MergedInto,
        customer.PersonType,
        customer.Company,
        customer.Contacts ?? [],
        customer.ContactCount,
        customer.WithholdingTaxRates,
        customer.WithholdingAgentCities,
        customer.Region,
        customer.BillingProfiles,
        customer.RegionName,
        customer.Version);

    private static CustomerListItemResponse ToListItem(CustomerDto customer) => new(
        customer.Id,
        customer.Cuc,
        customer.Name,
        customer.IdentificationNumber,
        customer.Phone,
        customer.Email,
        customer.Country,
        customer.City,
        customer.Department,
        customer.CityName,
        customer.Classification,
        customer.IsActive,
        customer.IsComplete,
        customer.CreatedAt,
        customer.BusinessName,
        customer.PersonType,
        customer.Company,
        customer.ContactCount);
}
