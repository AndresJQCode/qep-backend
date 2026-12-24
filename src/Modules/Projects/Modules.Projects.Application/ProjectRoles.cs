using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record ListProjectRolesQuery(Guid TenantId) : IQuery<IReadOnlyList<ProjectRoleDto>>;

public sealed record ReplaceProjectRolesCommand(Guid TenantId, ReplaceProjectRolesRequest Request)
    : ICommand<IReadOnlyList<ProjectRoleDto>>;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el validador da el campo (<c>Roles[1].Name</c>), el dominio el código
/// (<c>projects.role.name_taken</c>). Valida el cuerpo y no el comando para que la ruta del error sea <c>Roles[i].Campo</c>.
/// </summary>
public sealed class ReplaceProjectRolesValidator : AbstractValidator<ReplaceProjectRolesRequest>
{
    public ReplaceProjectRolesValidator()
    {
        // Los dos topes van antes de las reglas por fila: sin ellos, una lista enorme paga una validación y un mapa errors por fila. El mensaje
        // de roles es el mismo que da ProjectRoleCatalog, que sigue siendo la red del dominio.
        RuleFor(request => request.Roles)
            .NotNull()
            .Must(roles => roles!.Count <= ProjectRoleCatalog.MaxRoles)
            .WithMessage($"Puedes guardar hasta {ProjectRoleCatalog.MaxRoles} roles.")
            .When(request => request.Roles is not null, ApplyConditionTo.CurrentValidator);
        RuleForEach(request => request.Roles)
            .NotNull()
            .ChildRules(role =>
            {
                role.RuleFor(item => item!.Id)
                    .NotNull()
                    .NotEqual(Guid.Empty);
                role.RuleFor(item => item!.Name)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty().WithMessage("Escribe el nombre del rol.")
                    .Must(name => name!.Trim().Length <= ProjectRole.NameMaxLength)
                    .WithMessage($"El nombre del rol admite hasta {ProjectRole.NameMaxLength} caracteres.");
                // Sin rates, la tarifa de la moneda de la empresa es obligatoria (la pantalla de antes); con rates, manda esa lista y hourlyRate se ignora.
                role.RuleFor(item => item!.HourlyRate)
                    .Cascade(CascadeMode.Stop)
                    .HourlyRateAmount()
                    .When(item => item!.Rates is null);
                role.RuleFor(item => item!.Rates)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty().WithMessage("Escribe al menos una tarifa.")
                    .Must(rates => rates!.Count <= Currencies.All.Count)
                    .WithMessage($"Puedes guardar hasta {Currencies.All.Count} tarifas por rol.")
                    .When(item => item!.Rates is not null);
                role.RuleForEach(item => item!.Rates)
                    .NotNull()
                    .ChildRules(rate =>
                    {
                        rate.RuleFor(value => value!.Currency)
                            .Must(code => Currencies.IsSupported(code)).WithMessage("Elige una moneda disponible.");
                        rate.RuleFor(value => value!.HourlyRate)
                            .Cascade(CascadeMode.Stop)
                            .HourlyRateAmount();
                    })
                    .When(item => RatesWithinTheLimit(item!));
                // Una moneda repetida marca la segunda fila, con el campo que el formulario tiene. Una sola pasada sobre la lista entera.
                role.RuleFor(item => item!.Rates)
                    .Custom((rates, context) =>
                    {
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        for (var index = 0; index < rates!.Count; index++)
                        {
                            var code = rates[index]?.Currency?.Trim().ToUpperInvariant();
                            if (code is not null && Currencies.IsSupported(code) && !seen.Add(code))
                            {
                                context.AddFailure($"Rates[{index}].Currency", "Esa moneda ya tiene una tarifa.");
                            }
                        }
                    })
                    .When(item => item!.Rates is not null && RatesWithinTheLimit(item));
                role.RuleFor(item => item!.Archived).NotNull();
            })
            .When(WithinTheLimit);
    }

    private static bool WithinTheLimit(ReplaceProjectRolesRequest request) =>
        request.Roles is null || request.Roles.Count <= ProjectRoleCatalog.MaxRoles;

    private static bool RatesWithinTheLimit(ProjectRoleRequest role) =>
        role.Rates is null || role.Rates.Count <= Currencies.All.Count;
}

internal static class ProjectRoleRateRules
{
    /// <summary>Las reglas de una tarifa por hora escrita, sea la de `hourlyRate` o la de una fila de `rates`: obligatoria, de 0 al tope y con dos decimales.
    /// El llamador pone <c>Cascade(CascadeMode.Stop)</c> para que salga un solo mensaje por campo.</summary>
    public static IRuleBuilderOptions<T, decimal?> HourlyRateAmount<T>(this IRuleBuilder<T, decimal?> rule) =>
        rule.HourlyAmount(
            "Escribe la tarifa por hora.", "La tarifa no puede ser negativa.", "La tarifa es demasiado alta.",
            "La tarifa admite hasta dos decimales.", ProjectRole.MaxHourlyRate);

    /// <summary>La regla de un monto por hora escrito (tarifa o costo, tarjeta 672): obligatorio, de 0 al tope y con dos decimales, con los textos de
    /// quien la usa.</summary>
    public static IRuleBuilderOptions<T, decimal?> HourlyAmount<T>(
        this IRuleBuilder<T, decimal?> rule, string required, string negative, string tooHigh, string decimals, decimal max) =>
        rule.NotNull().WithMessage(required)
            .GreaterThanOrEqualTo(0m).WithMessage(negative)
            .LessThanOrEqualTo(max).WithMessage(tooHigh)
            .Must(amount => decimal.Round(amount!.Value, 2) == amount).WithMessage(decimals);
}

/// <summary>La lista de roles del tenant, en el orden guardado y con los archivados. Sin <c>projects.manage</c> la tarifa sale <c>null</c>.</summary>
public sealed class ListProjectRolesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRoleRepository roles,
    IProjectRoleQuotationCounts quotationCounts,
    ITenantDefaultCurrency tenantDefaultCurrency)
    : IQueryHandler<ListProjectRolesQuery, IReadOnlyList<ProjectRoleDto>>
{
    public async Task<IReadOnlyList<ProjectRoleDto>> HandleAsync(ListProjectRolesQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        return ProjectRoleMapping.ToDtos(
            await roles.ListAsync(query.TenantId, cancellationToken),
            await quotationCounts.CountAsync(query.TenantId, cancellationToken),
            await tenantDefaultCurrency.GetAsync(query.TenantId, cancellationToken),
            ProjectsAuthorization.CanSeeRates(executionContext));
    }
}

/// <summary>
/// Guarda la lista entera de roles en ese orden: crea los nuevos, renombra, cambia tarifa, archiva y restaura. Un rol guardado que
/// falta en el cuerpo es <c>validation.failed</c> en <c>Roles</c>: se archiva, no se borra.
/// </summary>
public sealed class ReplaceProjectRolesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRoleRepository roles,
    IProjectRoleQuotationCounts quotationCounts,
    ITenantDefaultCurrency tenantDefaultCurrency,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ReplaceProjectRolesRequest> validator)
    : ICommandHandler<ReplaceProjectRolesCommand, IReadOnlyList<ProjectRoleDto>>
{
    private static readonly string[] ChangedFields = ["roles"];

    public async Task<IReadOnlyList<ProjectRoleDto>> HandleAsync(
        ReplaceProjectRolesCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var tenantCurrency = await tenantDefaultCurrency.GetAsync(command.TenantId, cancellationToken);
        var current = await roles.ListAsync(command.TenantId, cancellationToken);
        var saved = current.ToDictionary(role => role.Id);
        // El validador ya garantizó que ningún campo es nulo.
        var inputs = command.Request.Roles!
            .Select(role => new ProjectRoleInput(
                role!.Id!.Value, role.Name!, RatesOf(role, saved, tenantCurrency), role.Archived!.Value))
            .ToList();
        var now = clock.UtcNow;
        foreach (var created in ProjectRoleCatalog.Replace(command.TenantId, current, inputs, tenantCurrency, now))
        {
            roles.Add(created);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.RolesReplaced,
            ProjectsAuditActions.Resources.RoleList,
            command.TenantId.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ProjectRoleMapping.ToDtos(
            await roles.ListAsync(command.TenantId, cancellationToken),
            await quotationCounts.CountAsync(command.TenantId, cancellationToken),
            tenantCurrency,
            ProjectsAuthorization.CanSeeRates(executionContext));
    }

    // Con rates mandan ellas (reemplazan todas y hourlyRate se ignora). Sin rates, el cuerpo cambia sólo la tarifa de la moneda de la empresa y
    // conserva las demás del rol guardado.
    private static RoleRates RatesOf(
        ProjectRoleRequest role, Dictionary<Guid, ProjectRole> saved, string tenantCurrency) =>
        role.Rates is { } rates
            ? RoleRates.Of(rates.Select(rate => (rate!.Currency!.Trim().ToUpperInvariant(), rate.HourlyRate!.Value)))
            : saved.TryGetValue(role.Id!.Value, out var existing)
            ? existing.RatesOf(tenantCurrency).With(tenantCurrency, role.HourlyRate!.Value)
            : RoleRates.Of((tenantCurrency, role.HourlyRate!.Value));
}

internal static class ProjectRoleMapping
{
    // QuotationCount sale del puerto de Quotations (D-17); el rol que ninguna cotización usa no aparece en él y vale 0.
    public static IReadOnlyList<ProjectRoleDto> ToDtos(
        IReadOnlyList<ProjectRole> roles,
        IReadOnlyDictionary<Guid, int> quotationCounts,
        string tenantCurrency,
        bool canSeeRates) =>
        roles
            .OrderBy(role => role.Position)
            .Select(role => new ProjectRoleDto(
                role.Id,
                role.Name,
                canSeeRates ? role.RateIn(tenantCurrency, tenantCurrency) : null,
                canSeeRates ? RatesOf(role, tenantCurrency) : null,
                role.IsArchived,
                quotationCounts.GetValueOrDefault(role.Id)))
            .ToList();

    // En el orden del catálogo de monedas, para que la pantalla dibuje las columnas sin conocerlo. Un rol viejo (sin moneda) trae su base en la de la empresa.
    private static IReadOnlyList<RoleRateDto> RatesOf(ProjectRole role, string tenantCurrency) =>
        [.. role.RatesOf(tenantCurrency).Entries
            .OrderBy(entry => Currencies.OrderOf(entry.Currency))
            .Select(entry => new RoleRateDto(entry.Currency, entry.HourlyRate))];
}
