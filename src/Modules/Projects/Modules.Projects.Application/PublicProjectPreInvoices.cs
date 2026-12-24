using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Application;

/// <summary>La consulta de la página pública de la prefactura (spec 2026-12-23, tarjeta 662). Es una lectura, pero viaja por <c>POST</c>: el
/// token va en el cuerpo, nunca en la ruta.</summary>
public sealed record LookupPublicProjectPreInvoiceQuery(string? TenantSlug, string? Token) : IQuery<PublicProjectPreInvoiceDto>;

/// <summary>El cliente acepta la prefactura desde el enlace del correo.</summary>
public sealed record AcceptPublicProjectPreInvoiceCommand(string? TenantSlug, string? Token) : ICommand<PublicProjectPreInvoiceDto>;

/// <summary>El cliente pide cambios desde el enlace del correo.</summary>
public sealed record RequestPublicProjectPreInvoiceChangesCommand(string? TenantSlug, string? Token, string? Comment)
    : ICommand<PublicProjectPreInvoiceDto>;

/// <summary>El comentario es obligatorio, con la misma regla que la respuesta a mano (422 en <c>comment</c>). El token <b>no</b> se valida:
/// mal formado es el 404 uniforme, no un 422 que diga «la forma está mal».</summary>
public sealed class RequestPublicProjectPreInvoiceChangesValidator : AbstractValidator<RequestPublicProjectPreInvoiceChangesCommand>
{
    public RequestPublicProjectPreInvoiceChangesValidator() =>
        RuleFor(command => command.Comment)
            .NotEmpty().WithMessage("Escribe qué hay que cambiar.")
            .MustFitThePreInvoiceComment();
}

/// <summary>Lo que un enlace abre: la empresa del slug, el proyecto, el cobro con sus prefacturas, la prefactura de ese envío y en qué está
/// el enlace (nunca <see cref="ProjectPreInvoiceLinkState.Replaced"/>: eso es el 404).</summary>
public sealed record PublicProjectPreInvoiceAccess(
    ServedPublicTenant Tenant,
    Project Project,
    ProjectCharge Charge,
    ProjectPreInvoice PreInvoice,
    ProjectPreInvoiceLinkState State);

/// <summary>
/// El enlace de la prefactura, resuelto, y la respuesta del cliente (spec 2026-12-23, tarjeta 662; calco de <c>PublicProjectApprovals</c>). Se
/// busca por el SHA-256 del token en la base, filtrada por la empresa del slug: el token nunca se compara en memoria y el de otra empresa no
/// aparece. Toda causa de «no hay» sale por un solo método, <see cref="NotFound"/>. El token nunca va a un log, a la auditoría ni a un error, y
/// ninguna clase de aquí registra nada. Sin sesión: no lee el contexto de ejecución.
/// </summary>
public sealed class PublicProjectPreInvoices(
    PublicTenantResolver tenants,
    IProjectPreInvoiceLinkRepository links,
    IProjectChargeRepository charges,
    IProjectRepository projects,
    ProjectPreInvoiceDocumentReader reader,
    IProjectsPublicLogo logos,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IClock clock)
{
    // Cuántas veces se vuelve a decidir encima de lo que otra petición escribió (como el envío del correo).
    private const int RespondAttempts = 3;

    /// <summary>El enlace del token, o el 404: slug sin empresa que atender, token mal formado, inexistente, de otra empresa o reemplazado.</summary>
    public async Task<PublicProjectPreInvoiceAccess> FindAsync(string? tenantSlug, string? token, CancellationToken cancellationToken)
    {
        var tenant = await tenants.FindServedAsync(tenantSlug, TenantModuleKeys.Projects, cancellationToken) ?? throw NotFound();
        if (!PublicLinkTokens.IsWellFormed(token))
        {
            throw NotFound();
        }

        var link = await links.FindByTokenHashAsync(tenant.TenantId, PublicLinkTokens.HashOf(token!), cancellationToken)
            ?? throw NotFound();
        var charge = await charges.FindByPreInvoiceAsync(tenant.TenantId, link.PreInvoiceId, cancellationToken) ?? throw NotFound();
        var project = await projects.FindAsync(tenant.TenantId, charge.ProjectId, cancellationToken) ?? throw NotFound();
        var state = charge.PreInvoiceLinkStateOf(link.Id);
        if (state == ProjectPreInvoiceLinkState.Replaced)
        {
            throw NotFound();
        }

        return new PublicProjectPreInvoiceAccess(
            tenant, project, charge, charge.PreInvoices.Single(preInvoice => preInvoice.SendId == link.Id), state);
    }

    /// <summary>El enlace que todavía se puede responder, o el 404, o el 409 sin motivo.</summary>
    public async Task<PublicProjectPreInvoiceAccess> FindOpenAsync(string? tenantSlug, string? token, CancellationToken cancellationToken)
    {
        var access = await FindAsync(tenantSlug, token, cancellationToken);
        return access.State == ProjectPreInvoiceLinkState.Open ? access : throw Closed();
    }

    /// <summary>
    /// Registra la respuesta del cliente sobre un enlace abierto y devuelve la página. El cliente no manda versión: la separa la del cobro. Si el
    /// guardado choca, se suelta lo rastreado, se vuelve a buscar y se decide otra vez (404 o 409 si ya no está abierto); tras
    /// <see cref="RespondAttempts"/> choques con el enlace todavía abierto sale el 412, porque decir «cerrada» sería falso.
    /// </summary>
    public async Task<PublicProjectPreInvoiceDto> RespondAsync(
        PublicProjectPreInvoiceAccess access,
        string? tenantSlug,
        string? token,
        ProjectPreInvoiceAnswer answer,
        string? comment,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        for (var attempt = 1; ; attempt++)
        {
            var now = clock.UtcNow;
            access.Charge.RespondPreInvoice(answer, comment, ProjectPreInvoiceResponder.Client, now);
            // Sin persona: el actor es el sistema, como al aprobar una cotización por el enlace. Quién respondió queda en respondedBy.
            auditPublisher.PublishSystem(
                access.Tenant.TenantId,
                ProjectsAuditActions.PreInvoiceResponded,
                ProjectsAuditActions.Resources.PreInvoice,
                access.PreInvoice.Id.ToString(),
                ProjectChargeWriter.PreInvoiceRespondedFields,
                now);
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return await ComposeAsync(access with { State = ProjectPreInvoiceLinkState.Answered }, cancellationToken);
            }
            catch (RequestConcurrencyException)
            {
                unitOfWork.DiscardPendingChanges();
                access = await FindOpenAsync(tenantSlug, token, cancellationToken);
                if (attempt >= RespondAttempts)
                {
                    throw;
                }
            }
        }
    }

    /// <summary>La página de un enlace abierto o respondido por el cliente; uno cerrado es el 409.</summary>
    public async Task<PublicProjectPreInvoiceDto> ComposeAsync(
        PublicProjectPreInvoiceAccess access, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (access.State == ProjectPreInvoiceLinkState.Closed)
        {
            throw Closed();
        }

        var source = await reader.ReadAsync(access.Project, access.Charge.Id, access.PreInvoice, cancellationToken);
        // Una empresa sin fila no tiene página que servir: la página no necesita defaults.
        var regional = source.Regional ?? throw NotFound();
        var answered = access.State == ProjectPreInvoiceLinkState.Answered;
        return PublicProjectPreInvoiceMapper.Map(
            source,
            regional,
            access.Tenant.Name,
            await logos.UrlAsync(access.Tenant.TenantId, cancellationToken),
            answered ? access.PreInvoice.Status.ToString() : nameof(ProjectPreInvoiceLinkState.Open),
            answered
                ? new PublicProjectPreInvoiceResponseDto(access.PreInvoice.RespondedAt!.Value, access.PreInvoice.Comment)
                : null);
    }

    /// <summary>El único 404 de la página, para toda causa: mensaje fijo y sin ids, así que el cuerpo es idéntico salvo <c>traceId</c> e
    /// <c>instance</c> (CA-2).</summary>
    internal static ResourceNotFoundException NotFound() =>
        new(ProjectsErrorCodes.PreInvoiceNotFound, "The pre-invoice link was not found.");

    /// <summary>El enlace existe pero ya no admite respuesta: un 409 que no le cuenta al cliente por qué.</summary>
    internal static ResourceConflictException Closed() =>
        new(ProjectsErrorCodes.PreInvoiceClosed, "This pre-invoice link no longer admits an answer.");
}

public sealed class LookupPublicProjectPreInvoiceHandler(PublicProjectPreInvoices preInvoices)
    : IQueryHandler<LookupPublicProjectPreInvoiceQuery, PublicProjectPreInvoiceDto>
{
    public async Task<PublicProjectPreInvoiceDto> HandleAsync(
        LookupPublicProjectPreInvoiceQuery query, CancellationToken cancellationToken)
    {
        var access = await preInvoices.FindAsync(query.TenantSlug, query.Token, cancellationToken);
        return await preInvoices.ComposeAsync(access, cancellationToken);
    }
}

/// <summary>Aceptar: el enlace (404) → abierto (409) → la respuesta.</summary>
public sealed class AcceptPublicProjectPreInvoiceHandler(PublicProjectPreInvoices preInvoices)
    : ICommandHandler<AcceptPublicProjectPreInvoiceCommand, PublicProjectPreInvoiceDto>
{
    public async Task<PublicProjectPreInvoiceDto> HandleAsync(
        AcceptPublicProjectPreInvoiceCommand command, CancellationToken cancellationToken)
    {
        var access = await preInvoices.FindOpenAsync(command.TenantSlug, command.Token, cancellationToken);
        return await preInvoices.RespondAsync(
            access, command.TenantSlug, command.Token, ProjectPreInvoiceAnswer.Accepted, comment: null, cancellationToken);
    }
}

/// <summary>Pedir cambios: el enlace (404) → abierto (409) → el comentario (422) → la respuesta. El validador va después del estado: no se
/// marca un campo de algo que ya cerró.</summary>
public sealed class RequestPublicProjectPreInvoiceChangesHandler(
    PublicProjectPreInvoices preInvoices,
    IValidator<RequestPublicProjectPreInvoiceChangesCommand> validator)
    : ICommandHandler<RequestPublicProjectPreInvoiceChangesCommand, PublicProjectPreInvoiceDto>
{
    public async Task<PublicProjectPreInvoiceDto> HandleAsync(
        RequestPublicProjectPreInvoiceChangesCommand command, CancellationToken cancellationToken)
    {
        var access = await preInvoices.FindOpenAsync(command.TenantSlug, command.Token, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        return await preInvoices.RespondAsync(
            access, command.TenantSlug, command.Token, ProjectPreInvoiceAnswer.ChangesRequested, command.Comment, cancellationToken);
    }
}
