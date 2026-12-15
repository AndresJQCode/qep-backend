using BuildingBlocks.Application;
using FluentValidation;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Settings;

/// <summary><c>PUT …/company</c> (<c>siigo.settings.manage</c>). <paramref name="ExpectedVersion"/> llega por <c>If-Match</c>.</summary>
public sealed record AssignSiigoCompanyCommand(Guid TenantId, Guid ConnectionId, Guid CompanyId, long ExpectedVersion)
    : ICommand<SiigoSettingsDto>;

/// <summary>La forma del cuerpo: 422 <c>validation.failed</c> con el campo en camelCase, para que el formulario marque el input.</summary>
public sealed class AssignSiigoCompanyValidator : AbstractValidator<AssignSiigoCompanyCommand>
{
    public AssignSiigoCompanyValidator()
    {
        RuleFor(command => command.CompanyId).NotEmpty();
        RuleFor(command => command.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

/// <summary>
/// Spec 2026-11-18 §5.3, paso 2, y spec 2026-12-15 (Facturación electrónica). En orden: tenant, permiso y módulo (403); la forma (422); la
/// conexión del tenant (403); la versión (412 <c>concurrency.conflict</c>, una comparación barata en memoria: la que garantiza el <c>If-Match</c> es la del espejo, que
/// vuelve a comparar contra lo que relee dentro de la transacción de la asignación); la empresa del tenant y activa (422
/// <c>siigo.settings.company_invalid</c>). La escritura ya no es de Siigo: la hace <see cref="ISiigoCompanyAssignments"/> sobre la
/// asignación común de Invoicing, con las mismas reglas que <c>PUT /invoicing/companies/{id}/provider</c>, y Invoicing refleja la empresa
/// en <c>siigo.settings.company_id</c> dentro de su transacción. Si otra conexión viva ya factura con esa empresa, 409
/// <c>siigo.settings.company_taken</c> como hoy; con facturas en envío o por confirmar en la conexión que se mueve, 409
/// <c>invoicing.assignment.open_invoices</c> (la ruta nueva lo hace igual: dos caminos, un resultado). La configuración que este handler
/// leyó la modificó otro contexto, así que se relee antes de armar la respuesta.
/// </summary>
public sealed class AssignSiigoCompanyHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoConnectionDirectory connections,
    ISiigoSettingsRepository settingsRepository,
    ISiigoCompanyDirectory companies,
    ISiigoCompanyAssignments assignments,
    ISiigoTaxRateDirectory taxRates,
    ISiigoMemberDirectory members,
    IValidator<AssignSiigoCompanyCommand> validator) : ICommandHandler<AssignSiigoCompanyCommand, SiigoSettingsDto>
{
    public async Task<SiigoSettingsDto> HandleAsync(AssignSiigoCompanyCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await SiigoSettingsSupport.AuthorizeAsync(executionContext, tenantModules, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var connection = await SiigoSettingsSupport.ConnectionAsync(connections, command.TenantId, command.ConnectionId, cancellationToken);
        var settings = await SiigoSettingsSupport.SettingsAsync(settingsRepository, command.TenantId, command.ConnectionId, cancellationToken);
        SiigoSettingsSupport.EnsureVersion(settings, command.ExpectedVersion);

        var company = await companies.FindCompanyAsync(command.TenantId, command.CompanyId, cancellationToken);
        if (company is not { IsActive: true })
        {
            throw new SiigoDomainException(
                SiigoErrorCodes.SettingsCompanyInvalid, "The company does not exist in this tenant or is not active.");
        }

        var outcome = await assignments.AssignAsync(
            command.TenantId, executionContext.SubjectId, command.ConnectionId, company.Id, command.ExpectedVersion, cancellationToken);
        if (outcome == SiigoCompanyAssignmentOutcome.CompanyTaken)
        {
            throw new ResourceConflictException(
                SiigoErrorCodes.SettingsCompanyTaken, "Another Siigo connection of this tenant already invoices with that company.");
        }

        await settingsRepository.ReloadAsync(settings, cancellationToken);
        return await SiigoSettingsSupport.ToDtoAsync(settings, connection, companies, taxRates, members, cancellationToken);
    }
}
