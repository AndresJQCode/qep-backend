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

/// <summary><c>PUT /settings/appearance</c>. Los dos colores <c>null</c> dejan a la Empresa sin colores: aquí
/// <c>null</c> no conserva lo guardado (spec 2026-12-12).</summary>
public sealed record UpdateTenantAppearanceCommand(
    TenantId TenantId,
    string? BrandColor,
    string? ActionColor,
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

public sealed class UpdateTenantAppearanceValidator : AbstractValidator<UpdateTenantAppearanceCommand>
{
    public UpdateTenantAppearanceValidator()
    {
        // Only the etag: the shape of each color is a domain rule with its own tenancy.appearance.* code
        // (CompanyColors). A length rule here would answer validation.failed instead.
        RuleFor(command => command.ExpectedETag).NotEmpty();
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
        return await writer.WriteAsync(
            command.TenantId,
            TenantSettingsSection.Identity,
            command.ExpectedETag,
            tenant => tenant.UpdateIdentity(command.DisplayName, clock.UtcNow),
            command.CorrelationId,
            cancellationToken);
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
        return await writer.WriteAsync(
            command.TenantId,
            TenantSettingsSection.Regional,
            command.ExpectedETag,
            tenant =>
            {
                // Same check and code as UpdateTenantSettingsHandler: the aggregate cannot see the catalogue.
                if (!Currencies.IsSupported(command.DefaultCurrency))
                {
                    throw new TenantDomainException(
                        "tenancy.settings.default_currency.invalid",
                        $"Currency '{command.DefaultCurrency}' is not in the catalogue.");
                }

                return tenant.UpdateRegional(
                    command.Country,
                    command.TimeZone,
                    command.DateFormat,
                    command.DefaultCurrency,
                    command.NumberFormat,
                    command.Language,
                    clock.UtcNow);
            },
            command.CorrelationId,
            cancellationToken);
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
        return await writer.WriteAsync(
            command.TenantId,
            TenantSettingsSection.Customers,
            command.ExpectedETag,
            tenant => tenant.UpdateCustomerRequirements(
                command.PersonTypeRequirement is { } requirement
                    ? PersonTypeRequirementPolicy.Parse(requirement)
                    : null,
                command.CustomerFieldPolicy?.ToDomain(),
                clock.UtcNow),
            command.CorrelationId,
            cancellationToken);
    }
}

public sealed class UpdateTenantAppearanceHandler(
    ITenantRepository tenantRepository,
    ITenancyUnitOfWork unitOfWork,
    IExecutionContext executionContext,
    IAuditRecorder auditRecorder,
    IOutboxWriter outboxWriter,
    IClock clock,
    IValidator<UpdateTenantAppearanceCommand> validator,
    ITenantLogoStorage logoStorage)
    : ICommandHandler<UpdateTenantAppearanceCommand, TenantSettingsDto>
{
    public async Task<TenantSettingsDto> HandleAsync(
        UpdateTenantAppearanceCommand command,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var writer = new TenantSettingsSectionWriter(
            tenantRepository, unitOfWork, executionContext, auditRecorder, outboxWriter, clock, logoStorage);
        return await writer.WriteAsync(
            command.TenantId,
            TenantSettingsSection.Appearance,
            command.ExpectedETag,
            tenant => tenant.UpdateAppearance(command.BrandColor, command.ActionColor, clock.UtcNow),
            command.CorrelationId,
            cancellationToken);
    }
}

/// <summary>
/// Lo común a las escrituras por sección: tenant y permiso revalidados en el handler (403, nunca 404), el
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
    /// <summary>Tres intentos: el primero y dos reintentos tras un choque del token <c>Version</c>.</summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// Carga, comprueba el etag de la sección, aplica y commitea. Sin cambios no escribe nada: 200 con los mismos etags.
    /// </summary>
    /// <remarks>
    /// Revisión I-1: el token <c>Version</c> de EF frena el commit si otra escritura (otra sección, el logo, suspender
    /// o reactivar) ganó entre la carga y el commit. El contrato dice que eso no es un 412 para esta sección, así que
    /// se descarta lo pendiente (agregado, auditoría y outbox: salen una sola vez), se recarga y se vuelve a comprobar
    /// el etag de <b>esta</b> sección: si cambió, quien ganó tocó estos mismos campos y el 412 es legítimo; si no, se
    /// reaplica. Tras <see cref="MaxAttempts"/> choques sale el 412 de siempre.
    /// </remarks>
    public async Task<TenantSettingsDto> WriteAsync(
        TenantId tenantId,
        TenantSettingsSection section,
        string expectedETag,
        Func<Tenant, bool> apply,
        string correlationId,
        CancellationToken cancellationToken)
    {
        EnsureAuthorized(tenantId);

        for (var attempt = 1; ; attempt++)
        {
            var tenant = await tenantRepository.GetAsync(tenantId, cancellationToken)
                ?? throw new ResourceNotFoundException(
                    "tenancy.tenant.not_found",
                    "Tenant settings were not found.");

            TenantSettingsPreconditions.EnsureSection(tenant, section, expectedETag);

            if (!apply(tenant))
            {
                return tenant.ToSettingsDto(logoStorage);
            }

            try
            {
                await CommitAsync(tenant, correlationId, cancellationToken);
                return tenant.ToSettingsDto(logoStorage);
            }
            catch (RequestConcurrencyException) when (attempt < MaxAttempts)
            {
                unitOfWork.DiscardPendingChanges();
            }
        }
    }

    private void EnsureAuthorized(TenantId tenantId)
    {
        if (executionContext.TenantId != tenantId ||
            !executionContext.HasPermission(TenancyPermissions.SettingsUpdate))
        {
            throw new RequestForbiddenException(
                "authorization.denied",
                "The subject cannot update tenant settings.");
        }
    }

    private async Task CommitAsync(Tenant tenant, string correlationId, CancellationToken cancellationToken)
    {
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
    }
}
