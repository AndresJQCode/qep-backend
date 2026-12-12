using BuildingBlocks.Application;
using FluentValidation;
using Modules.Customers.Domain;
using Modules.Tenancy.Application;

namespace Modules.Customers.Application;

public sealed record UpdateCustomerCommand(
    Guid TenantId,
    Guid CustomerId,
    string Name,
    string? BusinessName,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    string Country,
    Guid? CityId,
    string? CityName,
    Guid? ClassificationId,
    bool VatSurplus,
    // Tarjeta gXTzsqKn, caso 3: la versión que la pantalla cargó (el If-Match del PUT). Si ya no es la vigente, 412 y no se escribe nada.
    long ExpectedVersion,
    string? PersonType = null,
    // Spec impuestos por tipo §9.2: null no toca las tasas guardadas; una lista vacía las quita.
    IReadOnlyList<Guid>? WithholdingTaxRateIds = null,
    // Spec ReteICA por empresa §9.3: null no toca los municipios guardados; una lista vacía los quita.
    IReadOnlyList<WithholdingAgentCityRequest>? WithholdingAgentCities = null,
    // Spec 2026-11-23: el PUT reemplaza, así que null borra la región guardada (igual que CityName).
    Guid? RegionId = null,
    // Spec 2026-11-29: igual que RegionId, el PUT reemplaza y null borra la región escrita.
    string? RegionName = null) : ICommand<CustomerDto>, ICustomerWriteCommand;

// Mismas reglas que el POST, por inclusion y no por copia. Ver CustomerWriteRules.
public sealed class UpdateCustomerValidator : AbstractValidator<UpdateCustomerCommand>
{
    public UpdateCustomerValidator() => Include(new CustomerWriteRules());
}

public sealed class UpdateCustomerHandler(
    ICustomerRepository repository,
    IClientClassificationRepository classificationRepository,
    ICustomerTagRepository tagRepository,
    ICustomerTaxRateLookup taxRateLookup,
    ICustomerGeographyLookup geographyLookup,
    ICustomerCompanyDirectory companyDirectory,
    ICustomersUnitOfWork unitOfWork,
    ICustomersAuditPublisher auditPublisher,
    ICucGenerator cucGenerator,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<UpdateCustomerCommand> validator,
    IPhoneNumberNormalizer phoneNormalizer,
    ITenantDirectory tenantDirectory)
    : ICommandHandler<UpdateCustomerCommand, CustomerDto>
{
    public async Task<CustomerDto> HandleAsync(
        UpdateCustomerCommand command,
        CancellationToken cancellationToken)
    {
        // Autorizar antes de validar. Ver la razon en CreateCustomerHandler.
        CustomersAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, CustomersPermissions.CustomerManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        if (command.WithholdingTaxRateIds is { } taxRateIds)
        {
            await CustomerWithholdingRules.ValidateAsync(
                taxRateLookup, command.TenantId, taxRateIds, cancellationToken);
        }

        var agentCities = command.WithholdingAgentCities is { } requested
            ? await CustomerWithholdingAgentRules.ValidateAsync(geographyLookup, requested, cancellationToken)
            : null;

        await CustomerPersonTypeRequirement.EnsureSatisfiedAsync(
            tenantDirectory, command.TenantId, command.Country, command.PersonType, cancellationToken);
        _ = await CustomerRegionRules.ResolveRegionAsync(
            geographyLookup, command.Country, command.RegionId, command.RegionName, CustomerRegionRules.Customer, cancellationToken);

        var customer = await repository.FindAsync(
            command.TenantId,
            new CustomerId(command.CustomerId),
            cancellationToken)
            ?? throw CustomerNotFound.For(command.CustomerId);

        // Antes de pedir el CUC: Customer.Complete también rechaza, pero para entonces el consecutivo ya se quemó.
        customer.EnsureNotMerged();

        // Antes de pedir el CUC o escribir nada: quien guarda con una ficha vieja se entera, no pisa lo del otro. La carrera entre esta
        // lectura y el guardado la cierra el token de concurrencia de Customer.Version.
        if (customer.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The customer changed since it was loaded.");
        }

        // Despues de leer al cliente: la opcion B compara contra lo guardado (G14). Tambien antes del CUC.
        await CustomerFieldPolicyRequirement.EnsureSatisfiedAsync(
            tenantDirectory, command.TenantId, command, customer, cancellationToken);

        // Se resuelven aca, no solo por la FK de base: la respuesta del PUT lleva la ciudad, el
        // departamento y la clasificacion resueltos, igual que el detalle. Ademas, si la
        // clasificacion cambia, su prefijo es lo que Customer.Update usa para reescribir el CUC —
        // ver la regla de negocio documentada alla.
        var classification = await classificationRepository.ResolveForCustomerAsync(
            command.TenantId, command.ClassificationId, cancellationToken);
        // Solo un cliente colombiano tiene ciudad DIVIPOLA que resolver; uno de afuera escribe la
        // suya. Puede no venir: si hacia falta, ya lo rechazo la politica del tenant
        // (CustomerFieldPolicyRequirement). Sobre una ficha completa es puro
        // chequeo de existencia: el CUC no se reconstruye en un Update (el departamento de su
        // codigo es el del alta, no el vigente). Sobre una incompleta, la ciudad da el departamento
        // del CUC que se emite al completarla, como en el alta.
        // Sin `?.`: el validador ya exigio el pais NotEmpty. Ver la misma nota en CreateCustomer.
        var isColombian = string.Equals(
            command.Country.Trim(),
            Customer.ColombiaCountryCode,
            StringComparison.OrdinalIgnoreCase);
        var city = isColombian && command.CityId is { } cityId
            ? await geographyLookup.FindCityAsync(cityId, cancellationToken)
                ?? throw new CustomersDomainException(
                    "customers.customer.city_not_found",
                    "The city was not found.")
            : null;

        var now = clock.UtcNow;

        if (!customer.IsComplete)
        {
            // Spec 2026-10-10 §6.2: completar emite el CUC exactamente como el alta (CreateCustomer.cs) y
            // siembra la libreta como Create. Mismas reglas de validacion: el validador ya corrio arriba. El
            // normalizador va siempre: sin el, PhoneE164 quedaria en null y la bandeja dejaria de encontrar
            // al cliente por su numero.
            var sequence = await cucGenerator.NextAsync(command.TenantId, cancellationToken);
            var cuc = CucFormatter.Build(
                classification?.Prefix,
                city?.DepartmentDivipolaCode ?? CucFormatter.ForeignDepartmentCode,
                sequence);
            customer.Complete(
                cuc,
                command.Name,
                command.BusinessName,
                CustomerMapping.ToFirstAddress(command.Name, command.Address, city, command.Phone),
                CustomerMapping.ToIdentification(
                    command.IdentificationType, command.IdentificationNumber),
                PersonTypeParser.ParseOptional(command.PersonType),
                new CustomerContactInfo
                {
                    Phone = command.Phone,
                    Email = command.Email,
                    Address = command.Address,
                    Country = command.Country,
                    CityId = command.CityId,
                    CityName = command.CityName,
                    RegionId = command.RegionId,
                    RegionName = command.RegionName
                },
                CustomerMapping.ToCommercialInfo(
                    command.ClassificationId, command.VatSurplus),
                now,
                phoneNormalizer);
            ApplyWithholdingTaxRates(customer, command, agentCities, now);
            // D-A9: completar se audita aparte de una edicion.
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                CustomerAuditActions.Completed,
                customer.Id.ToString(),
                "success",
                now);
            await SaveAsync(customer, command.TenantId, cancellationToken);

            return await customer.ToDtoAsync(
                geographyLookup, classificationRepository, tagRepository, taxRateLookup, companyDirectory, cancellationToken);
        }

        // Los opcionales se mandan siempre, incluidos los null: el PUT reemplaza el recurso
        // entero, asi que un campo ausente se limpia. El CUC no esta en la firma porque no viaja
        // en el request — lo emite el backend al crear. Update si recibe el prefijo de la
        // clasificacion resuelta: lo usa para reescribir el CUC solo si la clasificacion cambio.
        // Sin clasificacion el prefijo llega nulo y el CUC se queda con sus ocho caracteres
        // estables.
        // `address`/`cityId` del request son el **domicilio del cliente** (spec 2026-09-18) y
        // nada mas: la libreta de envio tiene su propio recurso (`/customers/{id}/addresses`) y
        // no se toca desde aca. Espejar el domicilio en la principal era justo el acoplamiento
        // que hacia perder direcciones al marcar otra como principal y volver a guardar.
        customer.Update(
            command.Name,
            command.BusinessName,
            CustomerMapping.ToIdentification(
                command.IdentificationType, command.IdentificationNumber),
            // El PUT reemplaza el recurso entero: sin personType, el tipo se borra (spec 2026-10-26).
            PersonTypeParser.ParseOptional(command.PersonType),
            new CustomerContactInfo
            {
                Phone = command.Phone,
                Email = command.Email,
                Address = command.Address,
                Country = command.Country,
                CityId = command.CityId,
                CityName = command.CityName,
                RegionId = command.RegionId,
                RegionName = command.RegionName
            },
            CustomerMapping.ToCommercialInfo(
                command.ClassificationId, command.VatSurplus),
            classification?.Prefix,
            now,
            phoneNormalizer);
        ApplyWithholdingTaxRates(customer, command, agentCities, now);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "customers.customer.updated",
            customer.Id.ToString(),
            "success",
            now);
        await SaveAsync(customer, command.TenantId, cancellationToken);

        return await customer.ToDtoAsync(
            geographyLookup, classificationRepository, tagRepository, taxRateLookup, companyDirectory, cancellationToken);
    }

    // Sin el campo (frontend viejo) las tasas se quedan como están: el PUT reemplaza el recurso entero, pero este campo no
    // existía y borrarlo en silencio le quitaría la retención a un cliente que el formulario viejo ni muestra.
    // Los municipios de agente siguen la misma regla (spec ReteICA por empresa §9.3).
    private static void ApplyWithholdingTaxRates(
        Customer customer,
        UpdateCustomerCommand command,
        IReadOnlyList<WithholdingAgentCityEntry>? agentCities,
        DateTimeOffset now)
    {
        if (command.WithholdingTaxRateIds is { } taxRateIds)
        {
            customer.SetWithholdingTaxRates(taxRateIds, now);
        }

        if (agentCities is not null)
        {
            customer.SetWithholdingAgentCities(agentCities, now);
        }
    }

    // Completar y editar guardan por separado y los dos pueden chocar con el indice de la identificacion: en ambos el
    // dueño se relee despues del indice (spec clientes duplicados §3.1) y el 422 lo lleva en `existing`.
    private async Task SaveAsync(Customer customer, Guid tenantId, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (CustomersDomainException e) when (e.Code == CustomerIdentificationTaken.Code)
        {
            throw await CustomerIdentificationTaken.ResolveAsync(repository, tenantId, customer, e, cancellationToken);
        }
    }
}
