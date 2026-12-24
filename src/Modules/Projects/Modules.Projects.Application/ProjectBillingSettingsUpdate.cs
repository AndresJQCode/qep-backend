using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>PUT …/billing/settings</c> (spec 2026-12-23, tarjeta 650). Reemplaza los tres primeros valores: <c>CutDay</c>
/// <c>null</c> es «último día del mes». La cuenta viaja entera (banco, número y moneda) porque una cuenta de empresa no tiene id.
/// <c>PreInvoiceEnabled</c> (tarjeta 658) y <c>PurchaseOrderRequired</c> (tarjeta 664) son distintos: ausentes o <c>null</c> conservan lo guardado,
/// porque el PUT ya existía antes de ellos.</summary>
public sealed record UpdateProjectBillingSettingsRequest(
    int? CutDay, Guid? BillingCompanyId, ProjectBillingAccountRequest? BillingAccount, bool? PreInvoiceEnabled = null,
    bool? PurchaseOrderRequired = null);

/// <summary>La forma de <c>QuotationBillingAccountRequest</c>: los campos son anulables para que una ausencia sea un 422 con campo.</summary>
public sealed record ProjectBillingAccountRequest(string? BankName, string? AccountNumber, string? Currency);

public sealed record UpdateProjectBillingSettingsCommand(
    Guid TenantId, Guid ProjectId, long ExpectedVersion, UpdateProjectBillingSettingsRequest Request) : ICommand<ProjectBillingDto>;

/// <summary>Sólo lo que se comprueba sin la base. Qué empresa y qué cuenta valen lo decide el handler.</summary>
public sealed class UpdateProjectBillingSettingsValidator : AbstractValidator<UpdateProjectBillingSettingsRequest>
{
    public UpdateProjectBillingSettingsValidator()
    {
        RuleFor(request => request.CutDay).InclusiveBetween(1, 28).WithMessage("Elige un día entre 1 y 28.");

        When(request => request.BillingAccount is not null, () =>
        {
            RuleFor(request => request.BillingAccount!.BankName)
                .NotEmpty().WithMessage("Escribe el banco.")
                .MaximumLength(ProjectBillingAccount.BankNameMaxLength);
            RuleFor(request => request.BillingAccount!.AccountNumber)
                .NotEmpty().WithMessage("Escribe el número de cuenta.")
                .MaximumLength(ProjectBillingAccount.AccountNumberMaxLength);
            RuleFor(request => request.BillingAccount!.Currency)
                .NotEmpty().WithMessage("Elige la moneda.")
                .Length(3).WithMessage("La moneda tiene tres letras.");
        });
    }
}

/// <summary>
/// Guarda el día de corte, la empresa que factura, la cuenta y la opción de prefactura de un proyecto (spec 2026-12-23, tarjetas 650 y 658). El
/// endpoint exige <c>If-Match</c> con la <c>version</c> de <c>GET …/billing</c> (0 sin fila). Orden: permiso de cobros (403), validador (422),
/// proyecto 404, día de corte en un proyecto de precio fijo (422 <c>mode_invalid</c>), versión distinta 412 y las reglas de empresa. Un proyecto
/// con cotización sólo acepta nulos o lo mismo que la cotización (<c>from_quotation</c>) y no los guarda, salvo la cuenta de la empresa de la
/// cotización cuando ésta no la trae. Uno en blanco exige una empresa que exista y, si se elige, activa, con una cuenta suya en la
/// moneda del proyecto o ninguna (<c>company_invalid</c>); una vez elegida se cambia, no se quita (<c>company_required</c>). Sin cambios no sube la
/// versión ni audita. Responde con el plan de cobro, el mismo de <c>GET …/billing</c>.
/// </summary>
public sealed class UpdateProjectBillingSettingsHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settingsRepository,
    ProjectBillingPlanReader planReader,
    IProjectsCompanyLookup companies,
    ProjectBillingComposer composer,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IProjectChargeRepository charges,
    IValidator<UpdateProjectBillingSettingsRequest> validator)
    : ICommandHandler<UpdateProjectBillingSettingsCommand, ProjectBillingDto>
{
    private static readonly string[] PreInvoiceAccountFields = ["billingAccount"];

    public async Task<ProjectBillingDto> HandleAsync(UpdateProjectBillingSettingsCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        // Un proyecto de precio fijo no tiene corte; el resto de sus ajustes sí se guarda (tarjeta 658).
        if (plan.BillingMode != ProjectBillingMode.Executed && command.Request.CutDay is not null)
        {
            throw ProjectWriteRules.ChargeModeInvalid();
        }

        var settings = await settingsRepository.FindAsync(command.TenantId, project.Id, cancellationToken);
        if ((settings?.Version ?? 0) != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The billing settings changed after they were loaded.");
        }

        var request = command.Request;
        var (companyId, account) = project.QuotationId is null
            ? await ChosenByTheBlankProjectAsync(command.TenantId, plan, settings, request, cancellationToken)
            : await OfTheQuotationAsync(command.TenantId, plan, request, cancellationToken);

        var today = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).Today;
        var now = clock.UtcNow;
        var isNew = settings is null;
        settings ??= ProjectBillingSettings.Create(command.TenantId, project.Id, now);
        var cutBefore = BillingCutSchedule.Of(plan.CutDay, settings).CutDay;
        var companyBefore = settings.BillingCompanyId;
        var accountBefore = settings.BillingAccount;
        var preInvoiceBefore = settings.PreInvoiceEnabled;
        var preInvoice = request.PreInvoiceEnabled ?? preInvoiceBefore;
        var purchaseOrderBefore = settings.PurchaseOrderRequired;
        var purchaseOrder = request.PurchaseOrderRequired ?? purchaseOrderBefore;
        var changed = settings.ChangeBilling(
            new ProjectBillingChange(request.CutDay, companyId, account, preInvoice, purchaseOrder), plan.CutDay, today, now);
        if (changed)
        {
            if (isNew)
            {
                settingsRepository.Add(settings);
            }

            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.BillingSettingsUpdated,
                ProjectsAuditActions.Resources.Project,
                project.Id.ToString(),
                "success",
                ChangedFields(
                    cutBefore != request.CutDay, companyBefore != companyId, accountBefore != account, preInvoiceBefore != preInvoice,
                    purchaseOrderBefore != purchaseOrder),
                now);
        }

        // Con los ajustes como quedan, aunque nada haya cambiado: así volver a guardar completa la prefactura que nació sin cuenta.
        var completed = await CompletePreInvoiceAccountsAsync(command.TenantId, project, plan, settings, now, cancellationToken);
        if (changed || completed)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, plan, settings, today, cancellationToken);
    }

    // La cuenta que se elige completa las prefacturas sin responder que no la tenían (tarjeta 658); si es de quien factura cada cobro lo decide
    // el agregado. La versión de los ajustes no sube por esto: sube la de cada cobro.
    private async Task<bool> CompletePreInvoiceAccountsAsync(
        Guid tenantId,
        Project project,
        ProjectsBillingPlan plan,
        ProjectBillingSettings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (settings.BillingAccount is null)
        {
            return false;
        }

        var payee = ProjectBillingIssuerFacts.PayeeOf(project.QuotationId is not null, plan.Issuer, settings);
        var completed = false;
        foreach (var charge in await charges.ListMissingPreInvoiceAccountAsync(tenantId, project.Id, cancellationToken))
        {
            if (!charge.CompletePreInvoiceAccount(payee, now))
            {
                continue;
            }

            completed = true;
            auditPublisher.Publish(
                tenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.PreInvoiceAccountSet,
                ProjectsAuditActions.Resources.PreInvoice,
                charge.LatestPreInvoice!.Id.ToString(),
                "success",
                PreInvoiceAccountFields,
                now);
        }

        return completed;
    }

    // Los nombres de los campos que cambian, nunca sus valores.
    private static List<string> ChangedFields(bool cutDay, bool company, bool account, bool preInvoice, bool purchaseOrder)
    {
        List<string> fields = [];
        if (cutDay)
        {
            fields.Add("cutDay");
        }

        if (company)
        {
            fields.Add("billingCompany");
        }

        if (account)
        {
            fields.Add("billingAccount");
        }

        if (preInvoice)
        {
            fields.Add("preInvoiceEnabled");
        }

        if (purchaseOrder)
        {
            fields.Add("purchaseOrderRequired");
        }

        return fields;
    }

    // En un proyecto con cotización la empresa es la que el cliente aprobó: se acepta repetirla y no se guarda. La cuenta igual, salvo que la
    // cotización no la traiga: entonces se elige una de esa empresa en la moneda del proyecto y se guarda sin empresa (tarjeta 658).
    private async Task<(Guid?, ProjectBillingAccount?)> OfTheQuotationAsync(
        Guid tenantId, ProjectsBillingPlan plan, UpdateProjectBillingSettingsRequest request, CancellationToken cancellationToken)
    {
        var issuer = plan.Issuer;
        var chooses = issuer is not null && !ProjectBillingIssuerFacts.BringsAccount(issuer);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request.BillingCompanyId is { } companyId && companyId != issuer?.CompanyId)
        {
            errors["BillingCompanyId"] = ["La empresa que factura es la de la cotización."];
        }

        if (!chooses
            && request.BillingAccount is { } account
            && !(issuer is not null && Matches(account, issuer.BankName, issuer.AccountNumber, issuer.AccountCurrency)))
        {
            errors["BillingAccount"] = ["La cuenta de cobro es la de la cotización."];
        }

        if (errors.Count != 0)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.BillingFromQuotation, "The billing company of a quoted project comes from its quotation.", errors);
        }

        if (!chooses || request.BillingAccount is not { } wanted)
        {
            return (null, null);
        }

        var company = await companies.FindAsync(tenantId, issuer!.CompanyId, cancellationToken);
        return (null, AccountOfCompany(company, plan.Currency, wanted));
    }

    // Se guarda la cuenta como la tiene la empresa, no como se escribió.
    private static ProjectBillingAccount AccountOfCompany(
        ProjectsCompanyFacts? company, string currency, ProjectBillingAccountRequest wanted)
    {
        var found = company?.BankAccounts.FirstOrDefault(account =>
            string.Equals(account.Currency, currency, StringComparison.OrdinalIgnoreCase)
            && Matches(wanted, account.BankName, account.AccountNumber, account.Currency));
        return found is null
            ? throw ProjectWriteRules.BillingAccountInvalid()
            : new ProjectBillingAccount(found.BankName, found.AccountNumber, found.Currency);
    }

    private async Task<(Guid?, ProjectBillingAccount?)> ChosenByTheBlankProjectAsync(
        Guid tenantId,
        ProjectsBillingPlan plan,
        ProjectBillingSettings? settings,
        UpdateProjectBillingSettingsRequest request,
        CancellationToken cancellationToken)
    {
        if (request.BillingCompanyId is not { } companyId)
        {
            if (settings?.BillingCompanyId is not null)
            {
                throw ProjectWriteRules.ChargeCompanyRequired();
            }

            return request.BillingAccount is null ? (null, null) : throw ProjectWriteRules.BillingAccountInvalid();
        }

        var company = await companies.FindAsync(tenantId, companyId, cancellationToken);
        if (company is null || (!company.IsActive && companyId != settings?.BillingCompanyId))
        {
            throw ProjectWriteRules.BillingCompanyInvalid();
        }

        return request.BillingAccount is not { } wanted
            ? (companyId, null)
            : (companyId, AccountOfCompany(company, plan.Currency, wanted));
    }

    // La comparación de QuotationBillingAccountVerifier: banco sin mayúsculas, número exacto y moneda, los tres recortados.
    private static bool Matches(ProjectBillingAccountRequest wanted, string? bankName, string? accountNumber, string currency) =>
        string.Equals(wanted.BankName?.Trim(), bankName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(wanted.AccountNumber?.Trim(), accountNumber, StringComparison.Ordinal)
        && string.Equals(wanted.Currency?.Trim(), currency, StringComparison.OrdinalIgnoreCase);
}
