using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/purchase-orders/files</c>: lo que el navegador declara del archivo que va a subir.</summary>
public sealed record OpenClientPurchaseOrderUploadRequest(string? Name, string? MimeType, long? SizeBytes);

/// <summary>El cuerpo de <c>POST …/purchase-orders</c> (tarjeta 664). <c>MilestoneIds</c> y <c>ChargeIds</c> nulos valen como vacíos; una orden sin
/// nada que cubrir se acepta y se asigna después.</summary>
public sealed record CreateClientPurchaseOrderRequest(
    string? Number,
    DateOnly? IssuedOn,
    decimal? Amount,
    IReadOnlyList<Guid>? MilestoneIds,
    IReadOnlyList<Guid>? ChargeIds,
    string? Note,
    Guid? FileId);

/// <summary>El cuerpo de anular una orden: sólo el motivo.</summary>
public sealed record VoidClientPurchaseOrderRequest(string? Reason);

/// <summary>El cuerpo de <c>PUT …/charges/{chargeId}/purchase-order</c>; <c>null</c> quita la orden.</summary>
public sealed record SetProjectChargePurchaseOrderRequest(Guid? PurchaseOrderId);

public sealed record ListClientPurchaseOrdersQuery(Guid TenantId, Guid ProjectId) : IQuery<IReadOnlyList<ClientPurchaseOrderDto>>;

public sealed record GetClientPurchaseOrderDownloadQuery(Guid TenantId, Guid ProjectId, Guid OrderId)
    : IQuery<ClientPurchaseOrderDownloadDto>;

public sealed record OpenClientPurchaseOrderUploadCommand(Guid TenantId, Guid ProjectId, OpenClientPurchaseOrderUploadRequest Request)
    : ICommand<ClientPurchaseOrderUploadSessionDto>;

public sealed record CreateClientPurchaseOrderCommand(Guid TenantId, Guid ProjectId, CreateClientPurchaseOrderRequest Request)
    : ICommand<ClientPurchaseOrderDto>;

public sealed record VoidClientPurchaseOrderCommand(Guid TenantId, Guid ProjectId, Guid OrderId, VoidClientPurchaseOrderRequest Request)
    : ICommand<ClientPurchaseOrderDto>;

public sealed record SetProjectChargePurchaseOrderCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, SetProjectChargePurchaseOrderRequest Request)
    : ICommand<ProjectChargeDto>;

public sealed class OpenClientPurchaseOrderUploadValidator : AbstractValidator<OpenClientPurchaseOrderUploadRequest>
{
    public OpenClientPurchaseOrderUploadValidator()
    {
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el nombre del archivo.")
            .Must(ClientPurchaseOrderFilePolicy.IsAllowedName).WithMessage("Sube un PDF o una imagen (JPG, PNG o WEBP).");
        RuleFor(request => request.MimeType)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Indica el tipo del archivo.")
            .Must((request, mimeType) => !ClientPurchaseOrderFilePolicy.IsAllowedName(request.Name)
                || ClientPurchaseOrderFilePolicy.IsMatchingType(request.Name, mimeType))
            .WithMessage("El tipo del archivo no corresponde a su extensión.");
        RuleFor(request => request.SizeBytes)
            .Must(size => size is > 0 and <= ClientPurchaseOrderFilePolicy.MaxSizeBytes)
            .WithMessage("El archivo debe pesar entre 1 byte y 10 MB.");
    }
}

/// <summary>Texto libre ⇒ validador (CLAUDE.md): da el campo. El archivo no va aquí: su ausencia y todo lo que esté mal con él es el mismo
/// <c>projects.purchase_order.file_invalid</c>, que da el handler.</summary>
public sealed class CreateClientPurchaseOrderValidator : AbstractValidator<CreateClientPurchaseOrderRequest>
{
    private const int MaxIds = 500;

    public CreateClientPurchaseOrderValidator()
    {
        RuleFor(request => request.Number)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el número de la orden.")
            .Must(number => number!.Trim().Length <= ClientPurchaseOrder.NumberMaxLength)
            .WithMessage($"El número de la orden admite hasta {ClientPurchaseOrder.NumberMaxLength} caracteres.")
            .WithoutNullCharacter("El número de la orden tiene un carácter no permitido.");
        RuleFor(request => request.IssuedOn).NotNull().WithMessage("Elige la fecha de la orden.");
        RuleFor(request => request.Amount)
            .Cascade(CascadeMode.Stop)
            .GreaterThan(0m).WithMessage("El valor debe ser mayor que cero.")
            .PrecisionScale(18, 2, ignoreTrailingZeros: true).WithMessage("El valor admite hasta 2 decimales.")
            .When(request => request.Amount is not null);
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= ClientPurchaseOrder.NoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {ClientPurchaseOrder.NoteMaxLength} caracteres.")
            .WithoutNullCharacter("La nota tiene un carácter no permitido.");
        RuleFor(request => request.MilestoneIds)
            .Must(ids => ids!.Count <= MaxIds && !ids.Contains(Guid.Empty))
            .When(request => request.MilestoneIds is not null)
            .WithMessage($"Elige hasta {MaxIds} hitos válidos.");
        RuleFor(request => request.ChargeIds)
            .Must(ids => ids!.Count <= MaxIds && !ids.Contains(Guid.Empty))
            .When(request => request.ChargeIds is not null)
            .WithMessage($"Elige hasta {MaxIds} cobros válidos.");
    }
}

/// <summary>El motivo de anular: la misma regla que el de anular un cobro. La clave del 422 queda <c>reason</c>.</summary>
public sealed class VoidClientPurchaseOrderValidator : AbstractValidator<VoidClientPurchaseOrderRequest>
{
    public VoidClientPurchaseOrderValidator() => RuleFor(request => request.Reason).ChargeReason();
}

/// <summary>Las órdenes del proyecto, de la más nueva a la más vieja, también las anuladas. 403, proyecto 404.</summary>
public sealed class ListClientPurchaseOrdersHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IClientPurchaseOrderRepository orders,
    IProjectChargeRepository charges)
    : IQueryHandler<ListClientPurchaseOrdersQuery, IReadOnlyList<ClientPurchaseOrderDto>>
{
    public async Task<IReadOnlyList<ClientPurchaseOrderDto>> HandleAsync(
        ListClientPurchaseOrdersQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        var all = await charges.ListByProjectAsync(query.TenantId, project.Id, cancellationToken);
        return [.. (await orders.ListByProjectAsync(query.TenantId, project.Id, cancellationToken))
            .Select(order => ClientPurchaseOrderDto.Of(order, all))];
    }
}

/// <summary>Abre la subida del archivo de una orden. 403, validador (422), proyecto 404. El dueño del archivo es el proyecto.</summary>
public sealed class OpenClientPurchaseOrderUploadHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IClientPurchaseOrderFiles files,
    IValidator<OpenClientPurchaseOrderUploadRequest> validator)
    : ICommandHandler<OpenClientPurchaseOrderUploadCommand, ClientPurchaseOrderUploadSessionDto>
{
    public async Task<ClientPurchaseOrderUploadSessionDto> HandleAsync(
        OpenClientPurchaseOrderUploadCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var request = command.Request;
        var session = await files.OpenUploadAsync(
            command.TenantId, project.Id, request.Name!.Trim(), request.MimeType!.Trim(), request.SizeBytes!.Value, cancellationToken);
        return new ClientPurchaseOrderUploadSessionDto(session.FileId, session.UploadUrl.AbsoluteUri, session.Headers);
    }
}

/// <summary>
/// Registra una orden de compra del cliente (tarjeta 664). Orden: permiso de cobros (403), validador (422), proyecto 404, hito fuera del plan
/// 404 <c>projects.milestone.not_found</c>, archivo 422 <c>file_invalid</c> y, bajo el candado (<see cref="ClientPurchaseOrderWriter"/>), los
/// errores de los cobros. La subida se completa antes de abrir la transacción. Los hitos se validan contra
/// <see cref="ProjectBillingPlanReader"/>, donde vive el plan entero del proyecto.
/// </summary>
public sealed class CreateClientPurchaseOrderHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    IClientPurchaseOrderFiles files,
    ClientPurchaseOrderWriter writer,
    IValidator<CreateClientPurchaseOrderRequest> validator,
    IClock clock)
    : ICommandHandler<CreateClientPurchaseOrderCommand, ClientPurchaseOrderDto>
{
    public async Task<ClientPurchaseOrderDto> HandleAsync(
        CreateClientPurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var request = command.Request;
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        var milestones = (request.MilestoneIds ?? []).Distinct().ToList();
        var inPlan = plan.Milestones.Select(milestone => milestone.Id).ToHashSet();
        if (milestones.FirstOrDefault(id => !inPlan.Contains(id)) is var unknown && unknown != Guid.Empty)
        {
            throw ProjectsNotFound.Milestone(unknown);
        }

        var (fileId, fileName) = await CompleteFileAsync(command.TenantId, project.Id, request.FileId, cancellationToken);

        var (order, charges) = await writer.CreateAsync(
            command.TenantId,
            project.Id,
            new ClientPurchaseOrderData(
                request.Number!, request.IssuedOn!.Value, request.Amount, plan.Currency, request.Note, fileId, fileName, milestones),
            request.ChargeIds ?? [],
            cancellationToken);
        return ClientPurchaseOrderDto.Of(order, charges);
    }

    // Falta, no existe, de otro proyecto o empresa, sin subir, rechazado o viejo: el mismo 422, para no decir de quién es un id ajeno.
    private async Task<(Guid FileId, string FileName)> CompleteFileAsync(
        Guid tenantId, Guid projectId, Guid? fileId, CancellationToken cancellationToken)
    {
        if (fileId is { } id && id != Guid.Empty)
        {
            var file = await files.CompleteAsync(tenantId, projectId, id, cancellationToken);
            if (file is { State: ClientPurchaseOrderFileState.Available, FileName: { } name, UploadedAt: { } uploadedAt }
                && clock.UtcNow - uploadedAt <= ClientPurchaseOrderFilePolicy.MaxUploadAge)
            {
                return (id, name);
            }
        }

        throw new ProjectsDomainException(
            ProjectsErrorCodes.PurchaseOrderFileInvalid,
            "The purchase order file is missing or cannot be used.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { ["FileId"] = ["Vuelve a subir el archivo de la orden."] });
    }
}

/// <summary>Anula una orden. Orden: permiso (403), motivo (422), proyecto 404, orden 404, ya anulada 422 <c>already_voided</c>. Sin
/// <c>If-Match</c>, como anular un hito.</summary>
public sealed class VoidClientPurchaseOrderHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ClientPurchaseOrderWriter writer,
    IValidator<VoidClientPurchaseOrderRequest> validator)
    : ICommandHandler<VoidClientPurchaseOrderCommand, ClientPurchaseOrderDto>
{
    public async Task<ClientPurchaseOrderDto> HandleAsync(
        VoidClientPurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var (order, charges) = await writer.VoidAsync(
            command.TenantId, project.Id, command.OrderId, command.Request.Reason!, cancellationToken);
        return ClientPurchaseOrderDto.Of(order, charges);
    }
}

/// <summary>La URL del archivo de una orden, también de una anulada. 403, proyecto 404, orden 404; un archivo que ya no está disponible es el
/// mismo 404 <c>projects.purchase_order.not_found</c>.</summary>
public sealed class GetClientPurchaseOrderDownloadHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IClientPurchaseOrderRepository orders,
    IClientPurchaseOrderFiles files)
    : IQueryHandler<GetClientPurchaseOrderDownloadQuery, ClientPurchaseOrderDownloadDto>
{
    public async Task<ClientPurchaseOrderDownloadDto> HandleAsync(
        GetClientPurchaseOrderDownloadQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        var order = await orders.FindAsync(query.TenantId, project.Id, query.OrderId, cancellationToken)
            ?? throw ProjectsNotFound.PurchaseOrder(query.OrderId);
        var url = await files.CreateDownloadUrlAsync(query.TenantId, project.Id, order.FileId, cancellationToken)
            ?? throw ProjectsNotFound.PurchaseOrder(query.OrderId);
        return new ClientPurchaseOrderDownloadDto(url.AbsoluteUri);
    }
}

/// <summary>Pone, cambia o quita la orden de un cobro. El endpoint exige <c>If-Match</c> (428). Orden: permiso (403), proyecto 404 y, bajo el
/// candado, cobro 404, versión 412, orden 404, anulada 422 y la regla del cobro. Responde el cobro.</summary>
public sealed class SetProjectChargePurchaseOrderHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ClientPurchaseOrderWriter writer,
    ProjectChargeComposer composer)
    : ICommandHandler<SetProjectChargePurchaseOrderCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(
        SetProjectChargePurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        await writer.AssignAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            command.Request.PurchaseOrderId,
            cancellationToken);
        return await composer.ComposeOneAsync(command.TenantId, project, command.ChargeId, cancellationToken);
    }
}
