using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

// Spec 2026-11-30: cada card de /settings guarda sola, con su ruta y el etag de su sección como If-Match. El
// PUT /settings de siempre (UpdateTenantSettingsCommand) sigue igual para el frontend desplegado.

/// <summary><c>PUT /settings/identity</c>: el nombre. El logo va por <c>/identity/logo</c>.</summary>
public sealed record UpdateTenantIdentityCommand(
    TenantId TenantId,
    string DisplayName,
    string ExpectedETag,
    string CorrelationId) : ICommand<TenantSettingsDto>;

/// <summary><c>PUT /settings/regional</c>. Null <see cref="Language"/> keeps the stored one.</summary>
public sealed record UpdateTenantRegionalSettingsCommand(
    TenantId TenantId,
    string Country,
    string TimeZone,
    string DateFormat,
    string DefaultCurrency,
    string NumberFormat,
    string? Language,
    string ExpectedETag,
    string CorrelationId) : ICommand<TenantSettingsDto>;

/// <summary><c>PUT /settings/customers</c>. Each null keeps what is stored; a policy that comes brings its four
/// flags (spec 2026-11-09 6.7).</summary>
public sealed record UpdateTenantCustomerRequirementsCommand(
    TenantId TenantId,
    string? PersonTypeRequirement,
    CustomerFieldPolicyInput? CustomerFieldPolicy,
    string ExpectedETag,
    string CorrelationId) : ICommand<TenantSettingsDto>;

public sealed class UpdateTenantIdentityValidator : AbstractValidator<UpdateTenantIdentityCommand>
{
    public UpdateTenantIdentityValidator()
    {
        RuleFor(command => command.DisplayName).NotEmpty().MaximumLength(120);
        RuleFor(command => command.ExpectedETag).NotEmpty();
    }
}

public sealed class UpdateTenantRegionalSettingsValidator : AbstractValidator<UpdateTenantRegionalSettingsCommand>
{
    public UpdateTenantRegionalSettingsValidator()
    {
        // Same limits as UpdateTenantSettingsValidator. The shape of each value is a domain rule with its own
        // tenancy.settings.*.invalid code, which the form maps to the field. Unlike PUT /settings there is no
        // deployment window: no older frontend calls this route, so every field but the language is required.
        RuleFor(command => command.Country).NotEmpty().MaximumLength(2);
        RuleFor(command => command.TimeZone).NotEmpty().MaximumLength(100);
        RuleFor(command => command.DateFormat).NotEmpty().MaximumLength(30);
        RuleFor(command => command.DefaultCurrency).NotEmpty().MaximumLength(3);
        RuleFor(command => command.NumberFormat).NotEmpty().MaximumLength(10);
        RuleFor(command => command.Language).MaximumLength(10);
        RuleFor(command => command.ExpectedETag).NotEmpty();
    }
}

public sealed class UpdateTenantCustomerRequirementsValidator
    : AbstractValidator<UpdateTenantCustomerRequirementsCommand>
{
    public UpdateTenantCustomerRequirementsValidator()
    {
        // Only the column limit: an unknown value is a domain rule (PersonTypeRequirementPolicy.Parse).
        RuleFor(command => command.PersonTypeRequirement).MaximumLength(20);
        RuleFor(command => command.ExpectedETag).NotEmpty();

        // Same rules and field names as UpdateTenantSettingsValidator: if the policy comes, all four flags come.
        RuleFor(command => command.CustomerFieldPolicy!.Document).NotNull()
            .When(command => command.CustomerFieldPolicy is not null);
        RuleFor(command => command.CustomerFieldPolicy!.City).NotNull()
            .When(command => command.CustomerFieldPolicy is not null);
        RuleFor(command => command.CustomerFieldPolicy!.Document!.OnCustomerSave).NotNull()
            .When(command => command.CustomerFieldPolicy?.Document is not null);
        RuleFor(command => command.CustomerFieldPolicy!.Document!.OnBilling).NotNull()
            .When(command => command.CustomerFieldPolicy?.Document is not null);
        RuleFor(command => command.CustomerFieldPolicy!.City!.OnCustomerSave).NotNull()
            .When(command => command.CustomerFieldPolicy?.City is not null);
        RuleFor(command => command.CustomerFieldPolicy!.City!.OnBilling).NotNull()
            .When(command => command.CustomerFieldPolicy?.City is not null);
    }
}

public sealed class UpdateTenantIdentityHandler(
    ITenantRepository tenantRepository,
    ITenancyUnitOfWork unitOfWork,
    IExecutionContext executionContext,
    IAuditRecorder auditRecorder,
    IOutboxWriter outboxWriter,
    IClock clock,
    IValidator<UpdateTenantIdentityCommand> validator,
    ITenantLogoStorage logoStorage)
    : ICommandHandler<UpdateTenantIdentityCommand, TenantSettingsDto>
{
    public async Task<TenantSettingsDto> HandleAsync(
        UpdateTenantIdentityCommand command,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var writer = new TenantSettingsSectionWriter(
            tenantRepository, unitOfWork, executionContext, auditRecorder, outboxWriter, clock, logoStorage);
        var tenant = await writer.LoadAsync(
            command.TenantId, TenantSettingsSection.Identity, command.ExpectedETag, cancellationToken);

        var changed = tenant.UpdateIdentity(command.DisplayName, clock.UtcNow);

        return await writer.CommitAsync(tenant, changed, command.CorrelationId, cancellationToken);
    }
}

public sealed class UpdateTenantRegionalSettingsHandler(
    ITenantRepository tenantRepository,
    ITenancyUnitOfWork unitOfWork,
    IExecutionContext executionContext,
    IAuditRecorder auditRecorder,
    IOutboxWriter outboxWriter,
    IClock clock,
    IValidator<UpdateTenantRegionalSettingsCommand> validator,
    ITenantLogoStorage logoStorage)
    : ICommandHandler<UpdateTenantRegionalSettingsCommand, TenantSettingsDto>
{
    public async Task<TenantSettingsDto> HandleAsync(
        UpdateTenantRegionalSettingsCommand command,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var writer = new TenantSettingsSectionWriter(
            tenantRepository, unitOfWork, executionContext, auditRecorder, outboxWriter, clock, logoStorage);
        var tenant = await writer.LoadAsync(
            command.TenantId, TenantSettingsSection.Regional, command.ExpectedETag, cancellationToken);

        // Same check and code as UpdateTenantSettingsHandler: the aggregate cannot see the catalogue.
        if (!Currencies.IsSupported(command.DefaultCurrency))
        {
            throw new TenantDomainException(
                "tenancy.settings.default_currency.invalid",
                $"Currency '{command.DefaultCurrency}' is not in the catalogue.");
        }

        var changed = tenant.UpdateRegional(
            command.Country,
            command.TimeZone,
            command.DateFormat,
            command.DefaultCurrency,
            command.NumberFormat,
            command.Language,
            clock.UtcNow);

        return await writer.CommitAsync(tenant, changed, command.CorrelationId, cancellationToken);
    }
}

public sealed class UpdateTenantCustomerRequirementsHandler(
    ITenantRepository tenantRepository,
    ITenancyUnitOfWork unitOfWork,
    IExecutionContext executionContext,
    IAuditRecorder auditRecorder,
    IOutboxWriter outboxWriter,
    IClock clock,
    IValidator<UpdateTenantCustomerRequirementsCommand> validator,
    ITenantLogoStorage logoStorage)
    : ICommandHandler<UpdateTenantCustomerRequirementsCommand, TenantSettingsDto>
{
    public async Task<TenantSettingsDto> HandleAsync(
        UpdateTenantCustomerRequirementsCommand command,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var writer = new TenantSettingsSectionWriter(
            tenantRepository, unitOfWork, executionContext, auditRecorder, outboxWriter, clock, logoStorage);
        var tenant = await writer.LoadAsync(
            command.TenantId, TenantSettingsSection.Customers, command.ExpectedETag, cancellationToken);

        var changed = tenant.UpdateCustomerRequirements(
            command.PersonTypeRequirement is { } requirement
                ? PersonTypeRequirementPolicy.Parse(requirement)
                : null,
            command.CustomerFieldPolicy?.ToDomain(),
            clock.UtcNow);

        return await writer.CommitAsync(tenant, changed, command.CorrelationId, cancellationToken);
    }
}

/// <summary>
/// Lo común a las tres escrituras por sección: tenant y permiso revalidados en el handler (403, nunca 404), el
/// etag de la sección, y la auditoría y el outbox en la misma unidad de trabajo — los mismos que
/// <see cref="UpdateTenantSettingsHandler"/>: <c>tenancy.settings.updated</c> con <c>changedFields</c>.
/// </summary>
internal sealed class TenantSettingsSectionWriter(
    ITenantRepository tenantRepository,
    ITenancyUnitOfWork unitOfWork,
    IExecutionContext executionContext,
    IAuditRecorder auditRecorder,
    IOutboxWriter outboxWriter,
    IClock clock,
    ITenantLogoStorage logoStorage)
{
    public async Task<Tenant> LoadAsync(
        TenantId tenantId,
        TenantSettingsSection section,
        string expectedETag,
        CancellationToken cancellationToken)
    {
        if (executionContext.TenantId != tenantId ||
            !executionContext.HasPermission(TenancyPermissions.SettingsUpdate))
        {
            throw new RequestForbiddenException(
                "authorization.denied",
                "The subject cannot update tenant settings.");
        }

        var tenant = await tenantRepository.GetAsync(tenantId, cancellationToken)
            ?? throw new ResourceNotFoundException(
                "tenancy.tenant.not_found",
                "Tenant settings were not found.");

        TenantSettingsPreconditions.EnsureSection(tenant, section, expectedETag);
        return tenant;
    }

    /// <summary>Sin cambios no escribe nada: 200 con los mismos etags.</summary>
    public async Task<TenantSettingsDto> CommitAsync(
        Tenant tenant,
        bool changed,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!changed)
        {
            return tenant.ToSettingsDto(logoStorage);
        }

        IReadOnlyCollection<IDomainEvent> events = tenant.PullDomainEvents();
        var changedFields = events
            .OfType<TenantSettingsUpdatedDomainEvent>()
            .SelectMany(domainEvent => domainEvent.ChangedFields)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        auditRecorder.Record(
            tenant.Id.Value,
            executionContext.SubjectId,
            "tenancy.settings.updated",
            "tenant",
            tenant.Id.ToString(),
            "success",
            changedFields,
            clock.UtcNow);

        foreach (var domainEvent in events)
        {
            outboxWriter.Add(domainEvent, correlationId);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return tenant.ToSettingsDto(logoStorage);
    }
}
