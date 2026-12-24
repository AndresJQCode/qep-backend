using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record SetProjectChargeInvoiceCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, SetProjectChargeInvoiceRequest Request) : ICommand<ProjectChargeDto>;

public sealed record RemoveProjectChargeInvoiceCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, RemoveProjectChargeInvoiceRequest Request) : ICommand<ProjectChargeDto>;

public sealed record SetProjectChargePaymentCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, SetProjectChargePaymentRequest Request) : ICommand<ProjectChargeDto>;

public sealed record RemoveProjectChargePaymentCommand(Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion)
    : ICommand<ProjectChargeDto>;

/// <summary>El cuerpo de <c>PUT …/invoice</c>: el número de la factura hecha por fuera y su fecha. Los dos son obligatorios.</summary>
public sealed record SetProjectChargeInvoiceRequest(string? Number, DateOnly? IssuedOn);

/// <summary>El cuerpo de <c>DELETE …/invoice</c>: sólo el motivo.</summary>
public sealed record RemoveProjectChargeInvoiceRequest(string? Reason);

/// <summary>El cuerpo de <c>PUT …/payment</c>: la fecha del pago (obligatoria) y una nota opcional.</summary>
public sealed record SetProjectChargePaymentRequest(DateOnly? PaidOn, string? Note);

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. El número es obligatorio
/// y de hasta <see cref="ProjectCharge.InvoiceNumberMaxLength"/> caracteres, medido recortado; la fecha de la factura, obligatoria. Una fecha
/// futura no se rechaza: el contrato sólo lo pide en la del pago (D-11). Las claves del 422 quedan <c>number</c> e <c>issuedOn</c>.
/// </summary>
public sealed class SetProjectChargeInvoiceValidator : AbstractValidator<SetProjectChargeInvoiceRequest>
{
    public SetProjectChargeInvoiceValidator()
    {
        RuleFor(request => request.Number)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el número de la factura.")
            .Must(number => number!.Trim().Length <= ProjectCharge.InvoiceNumberMaxLength)
            .WithMessage($"El número de la factura admite hasta {ProjectCharge.InvoiceNumberMaxLength} caracteres.")
            .WithoutNullCharacter("El número de la factura tiene un carácter no permitido.");
        RuleFor(request => request.IssuedOn)
            .NotNull().WithMessage("Elige la fecha de la factura.");
    }
}

/// <summary>El motivo de quitar la factura: la misma regla y el mismo texto que el de anular un cobro (<see cref="ProjectWriteRules.ChargeReason"/>).
/// La clave del 422 queda <c>reason</c>.</summary>
public sealed class RemoveProjectChargeInvoiceValidator : AbstractValidator<RemoveProjectChargeInvoiceRequest>
{
    public RemoveProjectChargeInvoiceValidator() => RuleFor(request => request.Reason).ChargeReason();
}

/// <summary>
/// La fecha del pago es obligatoria y la nota, opcional y de hasta <see cref="ProjectCharge.PaymentNoteMaxLength"/> caracteres, medida
/// recortada. Que la fecha no sea posterior a hoy <b>no</b> va acá: «hoy» depende de la zona de la empresa (con I/O) y lo da el dominio
/// (<c>ProjectCharge.SetPayment</c>) con <c>validation.failed</c> en <c>paidOn</c>. Las claves del 422 quedan <c>paidOn</c> y <c>note</c>.
/// </summary>
public sealed class SetProjectChargePaymentValidator : AbstractValidator<SetProjectChargePaymentRequest>
{
    public SetProjectChargePaymentValidator()
    {
        RuleFor(request => request.PaidOn)
            .NotNull().WithMessage("Elige la fecha del pago.");
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= ProjectCharge.PaymentNoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {ProjectCharge.PaymentNoteMaxLength} caracteres.")
            .WithoutNullCharacter("La nota tiene un carácter no permitido.");
    }
}

/// <summary>
/// Escribe o corrige la factura hecha por fuera (spec 2026-12-22, tarjeta 635). El endpoint exige <c>If-Match</c> (428) antes del handler.
/// Orden: permiso de cobros (403), validador (422 <c>validation.failed</c> en <c>number</c> o <c>issuedOn</c>), proyecto 404, cobro 404, versión
/// distinta 412 y el agregado: borrador o anulado 422 <c>not_confirmed</c>, pagado <c>paid</c>, factura electrónica <c>invoice_electronic</c>, y al
/// final, con la prefactura activa y sin aceptar, <c>pre_invoice_not_accepted</c> (tarjeta 658) y, con la orden de compra exigida y sin una
/// vigente, <c>purchase_order_required</c> (tarjeta 664).
/// Los mismos valores responden 200 sin versión nueva ni auditoría. Se factura con el proyecto pausado y la versión del proyecto no cambia.
/// Responde 200 con el cobro.
/// </summary>
public sealed class SetProjectChargeInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeWriter writer,
    IValidator<SetProjectChargeInvoiceRequest> validator)
    : ICommandHandler<SetProjectChargeInvoiceCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(SetProjectChargeInvoiceCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);

        // El validador ya garantizó que el número y la fecha no son nulos.
        return await writer.SetInvoiceAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            command.Request.Number!,
            command.Request.IssuedOn!.Value,
            cancellationToken);
    }
}

/// <summary>
/// Quita la factura escrita a mano (spec 2026-12-22, tarjeta 635): el mismo orden que <see cref="SetProjectChargeInvoiceHandler"/> con el motivo
/// obligatorio (422 en <c>reason</c>), que queda guardado en el cobro. El agregado mira primero el pago: un cobro pagado es 422 <c>paid</c>
/// (primero se quita el pago); una factura electrónica, <c>invoice_electronic</c>; un cobro sin factura, <c>not_invoiced</c>. Deja el cobro
/// <c>Confirmed</c>, otra vez cobrable. Responde 200 con el cobro.
/// </summary>
public sealed class RemoveProjectChargeInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeWriter writer,
    IValidator<RemoveProjectChargeInvoiceRequest> validator)
    : ICommandHandler<RemoveProjectChargeInvoiceCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(RemoveProjectChargeInvoiceCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);

        return await writer.RemoveInvoiceAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            command.Request.Reason!,
            cancellationToken);
    }
}

/// <summary>
/// Marca o corrige el pago de un cobro (spec 2026-12-22, tarjeta 635). El endpoint exige <c>If-Match</c> (428) antes del handler. Orden: permiso
/// de cobros (403), validador (422 <c>validation.failed</c> en <c>paidOn</c> o <c>note</c>), proyecto 404, cobro 404, versión distinta 412 y el
/// agregado: uno sin facturar es 422 <c>not_invoiced</c> (también el del anticipo) y, después del estado, una fecha posterior a «hoy» es 422
/// <c>validation.failed</c> en <c>paidOn</c>. «Hoy» es el de la zona de la empresa (<see cref="ITenantClock"/>, nunca la fecha de la máquina).
/// Los mismos valores responden 200 sin versión nueva ni auditoría. Se paga con el proyecto pausado. Responde 200 con el cobro.
/// </summary>
public sealed class SetProjectChargePaymentHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    ProjectChargeWriter writer,
    IValidator<SetProjectChargePaymentRequest> validator)
    : ICommandHandler<SetProjectChargePaymentCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(SetProjectChargePaymentCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);

        // El validador ya garantizó que la fecha no es nula.
        return await writer.SetPaymentAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            command.Request.PaidOn!.Value,
            command.Request.Note,
            calendar.Today,
            cancellationToken);
    }
}

/// <summary>
/// Quita el pago de un cobro (spec 2026-12-22, tarjeta 635): sin cuerpo y con el mismo orden que <see cref="SetProjectChargePaymentHandler"/>.
/// Un cobro <c>Paid</c> vuelve a <c>Invoiced</c> con la misma factura; uno facturado y sin pago responde 200 sin cambios (ni versión nueva ni
/// auditoría: ya está como se pidió); uno sin facturar, 422 <c>not_invoiced</c>; y, sólo si había un pago que quitar, un anticipo que un cobro
/// vigente ya descontó, 422 <c>advance_applied</c> (tarjeta 655). Responde 200 con el cobro.
/// </summary>
public sealed class RemoveProjectChargePaymentHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeWriter writer)
    : ICommandHandler<RemoveProjectChargePaymentCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(RemoveProjectChargePaymentCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);

        return await writer.RemovePaymentAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion), cancellationToken);
    }
}
