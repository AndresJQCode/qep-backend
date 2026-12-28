using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Projects.Application;

namespace Modules.Projects.Api;

public static class ProjectsEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded project version is required.";

    private const string ChargeIfMatchRequired = "A valid If-Match header containing the loaded charge version is required.";

    private const string TeamIfMatchRequired =
        "A valid If-Match header containing the loaded version of the project billing settings is required (0 if it has none).";

    private static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, IfMatchRequired);

    public static IEndpointRouteBuilder MapProjectsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Tenant en la ruta, como loans y suppliers: la política frena a quien no tiene el permiso y el handler
        // (ProjectsAuthorization) a quien lo tiene en otro tenant.
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/projects")
            .WithTags("Projects");

        group.MapGet("/", ListProjectsAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<ProjectListDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Los literales «members» y «quotations» van antes de «{id:guid}»: las rutas con guid no los capturan, pero el orden documenta que no chocan.
        group.MapGet("/members", ListMembersAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<IReadOnlyList<ProjectMemberDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // Los literales «timer» y «timer/stop» van antes de «{id:guid}»: el orden documenta que no chocan con las rutas de un proyecto.
        group.MapGet("/timer", GetMyTimerAsync)
            .RequireAuthorization(ProjectsPermissions.Work)
            .Produces<RunningTimerDto>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // Spec 2026-12-22 (tarjeta 648): las horas sin cobrar de todos los proyectos por lo ejecutado. Es dinero, así que pide projects.billing.manage. El
        // literal «unbilled-time» no choca con «{id:guid}»: el guid no lo captura; va aquí con los demás literales.
        group.MapGet("/unbilled-time", ListUnbilledTimeAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<UnbilledTimeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/timer/stop", StopMyTimerAsync)
            .RequireAuthorization(ProjectsPermissions.Work)
            .Produces<StoppedTimerDto>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        group.MapGet("/quotations/{quotationId:guid}/project-preview", GetProjectPreviewAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectPreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/", CreateBlankAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<CreateBlankProjectRequest>("application/json")
            .Produces<ProjectBoardDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/from-quotation", CreateFromQuotationAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<CreateProjectFromQuotationRequest>("application/json")
            .Produces<ProjectBoardDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{id:guid}", GetProjectAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // El cronograma (tarjeta 782): fechas, días no laborables e hitos sin montos. Sin ETag: la versión va en el cuerpo, como en el tablero.
        group.MapGet("/{id:guid}/schedule", GetScheduleAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<ProjectScheduleDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Spec 2026-12-25 (tarjeta 784): varias fechas en un solo guardado, todo o nada. Sin ETag, como el GET: la versión va en el cuerpo.
        group.MapPut("/{id:guid}/schedule", SaveScheduleAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectScheduleDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Tarjeta 784: propone fechas para las historias sin fechas. Es POST porque lleva cuerpo, pero no escribe: sin If-Match ni 412.
        group.MapPost("/{id:guid}/schedule/suggest", SuggestScheduleAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectScheduleSuggestionDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Tarjeta 786: cómo quedaría el cronograma al guardar unas fechas, con las dependientes corridas. POST porque lleva cuerpo, pero no escribe.
        group.MapPost("/{id:guid}/schedule/preview", PreviewScheduleAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectSchedulePreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-12-25 (tarjeta 788): fija la línea base con las fechas de hoy. Sin cuerpo y sin ETag, como el PUT del cronograma.
        group.MapPost("/{id:guid}/schedule/baseline", SetScheduleBaselineAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectScheduleDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-12-25 (tarjeta 786): reemplaza las dependencias de una historia. Sin ETag, como el PUT del cronograma: la versión va en el cuerpo.
        group.MapPut("/{id:guid}/stories/{storyId:guid}/dependencies", SetStoryDependenciesAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectScheduleDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // La rentabilidad (tarjeta 673): dinero y costos, así que pide el permiso de cobros.
        group.MapGet("/{id:guid}/profitability", GetProfitabilityAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectProfitabilityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Spec 2026-12-22 (tarjeta 631): el plan de cobro. Es dinero, así que lleva su propio permiso y no projects.read ni projects.manage.
        group.MapGet("/{id:guid}/billing", GetBillingAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectBillingDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Spec 2026-12-23 (tarjeta 650): día de corte, empresa que factura y cuenta. If-Match con la versión de los ajustes (la de GET …/billing).
        group.MapPut("/{id:guid}/billing/settings", UpdateBillingSettingsAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<UpdateProjectBillingSettingsRequest>("application/json")
            .Produces<ProjectBillingDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-12-22 (tarjeta 645): el equipo del proyecto con el rol de cada persona. Leerlo pide projects.read (la tarifa sólo viaja con
        // projects.billing.manage, lo decide el compositor); guardarlo es dinero y pide projects.billing.manage. Reemplaza la lista entera, con el
        // If-Match de la versión de los ajustes de cobro (la de GET …/billing, 0 si no tienen fila) y no la del tablero.
        group.MapGet("/{id:guid}/team", GetTeamAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<ProjectTeamDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Spec 2026-12-22 (tarjeta 647): las horas del proyecto con su estado de cobro, y apartarlas del cobro. Leer pide projects.read (el valor y la
        // moneda sólo viajan con projects.billing.manage, lo decide el handler); apartarlas es dinero y pide projects.billing.manage. Los filtros y la
        // página son SQL. «billable» va después de «time-entries»: no choca con las rutas de una historia (…/stories/{storyId}/time-entries).
        group.MapGet("/{id:guid}/time-entries", ListProjectTimeEntriesAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<ProjectTimeEntryPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{id:guid}/time-entries/billable", SetTimeEntriesBillableAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<SetTimeEntriesBillableRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{id:guid}/team", ReplaceTeamAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<ReplaceProjectTeamRequest>("application/json")
            .Produces<ProjectTeamDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Tarjeta 668: el borrador de lo hecho fuera del alcance. Sin cuerpo y sin If-Match, como el de horas de abajo.
        group.MapPost("/{id:guid}/charges/out-of-scope", CreateOutOfScopeChargeAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectChargeDetailDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-12-23 (tarjeta 650): el borrador de cobro por horas. Sin If-Match: la carrera la cierran el candado del consecutivo y el índice
        // del borrador abierto (409 con el chargeId).
        group.MapPost("/{id:guid}/charges/drafts", CreateChargeDraftAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<CreateProjectChargeDraftRequest>("application/json")
            .Produces<ProjectChargeDetailDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Tarjeta 650: el detalle de un cobro; el de un borrador se calcula al leer.
        group.MapGet("/{id:guid}/charges/{chargeId:guid}", GetChargeAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectChargeDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Spec 2026-12-23 (tarjeta 651): desmarcar, confirmar y borrar el borrador, con el If-Match de la versión del cobro.
        group.MapPut("/{id:guid}/charges/{chargeId:guid}/lines", SetChargeLinesAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<SetProjectChargeLinesRequest>("application/json")
            .Produces<ProjectChargeDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/charges/{chargeId:guid}/confirm", ConfirmChargeAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectChargeDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapDelete("/{id:guid}/charges/{chargeId:guid}", DeleteChargeDraftAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectBillingDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-12-22 (tarjeta 633): marcar un hito o el soporte como cobrable. Dinero: mismo permiso que el plan de cobro. Sin cuerpo y sin
        // If-Match: no crean nada del tablero y la carrera la cierran el candado del consecutivo y los índices únicos.
        group.MapPost("/{id:guid}/milestones/{milestoneId:guid}/charge", ChargeMilestoneAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectChargeDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        group.MapPost("/{id:guid}/support/charge", ChargeSupportAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectChargeDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        // Anular: el motivo va en el cuerpo. Anular un hito pendiente no lleva If-Match (no hay cobro que versionar); anular un cobro sí, con la
        // versión del cobro (la del cuerpo del cobro, no la del tablero). Responden 200 con el cobro, no 201: no crean nada para el cliente (D-13).
        group.MapPost("/{id:guid}/milestones/{milestoneId:guid}/void", VoidMilestoneAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<VoidProjectChargeRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Quitar la exigencia del anticipo (tarjeta 638): sin If-Match y sin subir la versión del tablero (cobrar no choca con quien mueve
        // historias); el motivo va en el cuerpo y se guarda en Proyectos. Responde 204: el resultado es siempre el mismo.
        group.MapPost("/{id:guid}/advance-requirement/waive", WaiveAdvanceAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<WaiveProjectAdvanceRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{id:guid}/charges/{chargeId:guid}/void", VoidChargeAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<VoidProjectChargeRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Tarjeta 660: el PDF de la prefactura, que se arma al descargarlo. Sin If-Match: sólo lee.
        group.MapGet("/{id:guid}/charges/{chargeId:guid}/pre-invoice/pdf", GetPreInvoicePdfAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        // Spec 2026-12-23 (tarjeta 658): la prefactura de un cobro. Mismo permiso y mismo If-Match que facturarlo, y responden 200 con el cobro.
        group.MapPost("/{id:guid}/charges/{chargeId:guid}/pre-invoice", GeneratePreInvoiceAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Tarjeta 659: la manda al correo del cliente del proyecto. 502 cuando el proveedor de correo la rechaza.
        group.MapPost("/{id:guid}/charges/{chargeId:guid}/pre-invoice/send", SendPreInvoiceAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<SendProjectPreInvoiceRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapPost("/{id:guid}/charges/{chargeId:guid}/pre-invoice/respond", RespondPreInvoiceAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<RespondProjectPreInvoiceRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/charges/{chargeId:guid}/pre-invoice/void", VoidPreInvoiceAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<VoidProjectChargeRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-12-22 (tarjeta 635): la factura hecha por fuera y el pago de un cobro. Dinero: mismo permiso que el plan de cobro. Las cuatro
        // rutas piden el If-Match de la versión del cobro (la del cuerpo del cobro, no la del tablero) y responden 200 con el cobro entero, también
        // las de quitar: la pantalla repinta sin otro viaje.
        group.MapPut("/{id:guid}/charges/{chargeId:guid}/invoice", SetChargeInvoiceAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<SetProjectChargeInvoiceRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPut("/{id:guid}/charges/{chargeId:guid}/payment", SetChargePaymentAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<SetProjectChargePaymentRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // DELETE …/invoice lleva cuerpo (el motivo), el primero del repo. Las minimal APIs no infieren el cuerpo de un DELETE: el parámetro lleva
        // [FromBody] explícito o el host falla al armar la ruta.
        group.MapDelete("/{id:guid}/charges/{chargeId:guid}/invoice", RemoveChargeInvoiceAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<RemoveProjectChargeInvoiceRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapDelete("/{id:guid}/charges/{chargeId:guid}/payment", RemoveChargePaymentAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Tarjeta 664: las órdenes de compra del cliente. Dinero: el mismo permiso que el plan de cobro.
        group.MapGet("/{id:guid}/purchase-orders", ListClientPurchaseOrdersAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<IReadOnlyList<ClientPurchaseOrderDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/purchase-orders/files", OpenClientPurchaseOrderUploadAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<OpenClientPurchaseOrderUploadRequest>("application/json")
            .Produces<ClientPurchaseOrderUploadSessionDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{id:guid}/purchase-orders", CreateClientPurchaseOrderAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<CreateClientPurchaseOrderRequest>("application/json")
            .Produces<ClientPurchaseOrderDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{id:guid}/purchase-orders/{poId:guid}/void", VoidClientPurchaseOrderAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<VoidClientPurchaseOrderRequest>("application/json")
            .Produces<ClientPurchaseOrderDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{id:guid}/purchase-orders/{poId:guid}/download", DownloadClientPurchaseOrderAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<ClientPurchaseOrderDownloadDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/charges/{chargeId:guid}/purchase-order", SetChargePurchaseOrderAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<SetProjectChargePurchaseOrderRequest>("application/json")
            .Produces<ProjectChargeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/stories", CreateStoryAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<CreateProjectStoryRequest>("application/json")
            .Produces<ProjectStoryDetailDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapDelete("/{id:guid}/stories/{storyId:guid}", DeleteStoryAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/epics", CreateEpicAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ProjectEpicWriteRequest>("application/json")
            .Produces<ProjectBoardDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/optional-phases/{phaseId:guid}", AddOptionalPhaseAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<AddProjectOptionalPhaseRequest>(isOptional: true, "application/json")
            .Produces<ProjectBoardDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPut("/{id:guid}/epics/{epicId:guid}", RenameEpicAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ProjectEpicWriteRequest>("application/json")
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/epics/{epicId:guid}/delivery", RecordEpicDeliveryAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<RecordEpicDeliveryRequest>("application/json")
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapDelete("/{id:guid}/epics/{epicId:guid}/delivery", RevertEpicDeliveryAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<UpdateProjectRequest>("application/json")
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/pause", PauseAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/resume", ResumeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Tarjeta 804: los finales del proyecto y la vuelta. Como pausar: If-Match con la versión del tablero, que vuelve entero.
        group.MapPost("/{id:guid}/close", CloseAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<CloseProjectRequest>("application/json")
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/cancel", CancelAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<CancelProjectRequest>("application/json")
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/reopen", ReopenAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ProjectBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapGet("/{id:guid}/stories/{storyId:guid}", GetStoryAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<ProjectStoryDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/stories/{storyId:guid}", UpdateStoryAsync)
            .RequireAuthorization(ProjectsPermissions.Work)
            .Accepts<UpdateProjectStoryRequest>("application/json")
            .Produces<ProjectStoryDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/stories/{storyId:guid}/move", MoveStoryAsync)
            .RequireAuthorization(ProjectsPermissions.Work)
            .Accepts<MoveProjectStoryRequest>("application/json")
            .Produces<ProjectStoryDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/stories/{storyId:guid}/timer/start", StartTimerAsync)
            .RequireAuthorization(ProjectsPermissions.Work)
            .Produces<RunningTimerDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{id:guid}/stories/{storyId:guid}/time-entries", ListTimeEntriesAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<TimeEntryListDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/stories/{storyId:guid}/time-entries", LogTimeEntryAsync)
            .RequireAuthorization(ProjectsPermissions.Work)
            .Accepts<TimeEntryWriteRequest>("application/json")
            .Produces<TimeEntryListDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Política compuesta (work o manage): un gestor sin work edita el registro de otra persona; si es suyo o ajeno lo decide el handler.
        group.MapPut("/{id:guid}/stories/{storyId:guid}/time-entries/{entryId:guid}", UpdateTimeEntryAsync)
            .RequireAuthorization(ProjectsPolicies.TimeEntryWrite)
            .Accepts<TimeEntryWriteRequest>("application/json")
            .Produces<TimeEntryListDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/{id:guid}/stories/{storyId:guid}/time-entries/{entryId:guid}", DeleteTimeEntryAsync)
            .RequireAuthorization(ProjectsPolicies.TimeEntryWrite)
            .Produces<TimeEntryListDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{id:guid}/quoted-scope", GetQuotedScopeAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<QuotedScopeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/roles", ListRolesAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<IReadOnlyList<ProjectRoleDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/roles", ReplaceRolesAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ReplaceProjectRolesRequest>("application/json")
            .Produces<IReadOnlyList<ProjectRoleDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El costo por hora de los roles (tarjeta 672): ruta y permiso propios. Las rutas de roles no lo muestran nunca.
        group.MapGet("/roles/costs", ListRoleCostsAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Produces<IReadOnlyList<ProjectRoleCostDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/roles/{roleId:guid}/cost", SetRoleCostAsync)
            .RequireAuthorization(ProjectsPermissions.BillingManage)
            .Accepts<SetProjectRoleCostRequest>("application/json")
            .Produces<ProjectRoleCostDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/service-types", ListServiceTypesAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<IReadOnlyList<ServiceTypeDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/service-types", CreateServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ServiceTypeWriteRequest>("application/json")
            .Produces<ServiceTypeDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/service-types/{id:guid}", UpdateServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ServiceTypeWriteRequest>("application/json")
            .Produces<ServiceTypeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/service-types/{id:guid}/archive", ArchiveServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ServiceTypeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        group.MapPost("/service-types/{id:guid}/restore", RestoreServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ServiceTypeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        group.MapGet("/scope-templates", ListScopeTemplatesAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<IReadOnlyList<ScopeTemplateSummaryDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/scope-templates/{id:guid}", GetScopeTemplateAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<ScopeTemplateDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/scope-templates", CreateScopeTemplateAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ScopeTemplateWriteRequest>("application/json")
            .Produces<ScopeTemplateDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/scope-templates/{id:guid}", UpdateScopeTemplateAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ScopeTemplateWriteRequest>("application/json")
            .Produces<ScopeTemplateDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/scope-templates/{id:guid}", DeleteScopeTemplateAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        return endpoints;
    }

    /// <summary>El cronómetro corriendo de quien llama, o 204 sin cronómetro (calco de <c>TaskEndpoints.NextAsync</c>): la pantalla pregunta al
    /// abrir y un 204 le dice «no hay» sin tratarlo como error.</summary>
    private static async Task<IResult> GetMyTimerAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var timer = await dispatcher.QueryAsync(new GetMyTimerQuery(tenantId), cancellationToken);
        return timer is null ? Results.NoContent() : Results.Ok(timer);
    }

    /// <summary>Detiene el cronómetro de quien llama: 200 con el registro creado y las horas que la historia suma, o 204 si no había uno.</summary>
    private static async Task<IResult> StopMyTimerAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var stopped = await dispatcher.SendAsync(new StopMyTimerCommand(tenantId), cancellationToken);
        return stopped is null ? Results.NoContent() : Results.Ok(stopped);
    }

    /// <summary>Arranca el cronómetro en una historia (sin cuerpo: todo va en la ruta) y devuelve el cronómetro. No pide <c>If-Match</c>: el
    /// tiempo no es parte del tablero que protege la versión del proyecto.</summary>
    private static async Task<IResult> StartTimerAsync(
        Guid tenantId, Guid id, Guid storyId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new StartStoryTimerCommand(tenantId, id, storyId), cancellationToken));

    private static async Task<IResult> ListTimeEntriesAsync(
        Guid tenantId, Guid id, Guid storyId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListStoryTimeEntriesQuery(tenantId, id, storyId), cancellationToken));

    /// <summary>Registra tiempo a mano y devuelve la lista entera con su total (201, con la URL de la lista): la sección Tiempo repinta lista y
    /// total sin un segundo viaje. No pide <c>If-Match</c>.</summary>
    private static async Task<IResult> LogTimeEntryAsync(
        Guid tenantId, Guid id, Guid storyId, TimeEntryWriteRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var list = await dispatcher.SendAsync(new LogTimeEntryCommand(tenantId, id, storyId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/stories/{storyId}/time-entries", list);
    }

    /// <summary>Edita un registro y devuelve la lista entera con su total, por la misma razón que registrar.</summary>
    private static async Task<IResult> UpdateTimeEntryAsync(
        Guid tenantId,
        Guid id,
        Guid storyId,
        Guid entryId,
        TimeEntryWriteRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new UpdateTimeEntryCommand(tenantId, id, storyId, entryId, request), cancellationToken));

    /// <summary>Borra un registro y devuelve la lista que queda con su total, no un 204: la sección Tiempo repinta sin un segundo viaje.</summary>
    private static async Task<IResult> DeleteTimeEntryAsync(
        Guid tenantId, Guid id, Guid storyId, Guid entryId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new DeleteTimeEntryCommand(tenantId, id, storyId, entryId), cancellationToken));

    // waitingAdvance es un string y no un bool?: con bool? un valor que no es booleano lo rechaza el binder con 400, y el contrato dice 422
    // validation.failed como status. El handler lo interpreta, igual que hoursStatus.
    private static async Task<IResult> ListProjectsAsync(
        Guid tenantId,
        string? status,
        string? q,
        string? waitingAdvance,
        string? hoursStatus,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListProjectsQuery(tenantId, status, q, waitingAdvance, hoursStatus), cancellationToken));

    // projectId, memberId y through son opcionales; uno sin coincidencias da la vista vacía y no un 404, porque la pantalla pinta el estado vacío.
    private static async Task<IResult> ListUnbilledTimeAsync(
        Guid tenantId,
        Guid? projectId,
        Guid? memberId,
        DateOnly? through,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListUnbilledTimeQuery(tenantId, projectId, memberId, through), cancellationToken));

    private static async Task<IResult> GetProjectAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> GetScheduleAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectScheduleQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> SaveScheduleAsync(
        Guid tenantId,
        Guid id,
        SaveProjectScheduleRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SaveProjectScheduleCommand(tenantId, id, RequireVersion(httpContext), request), cancellationToken));

    private static async Task<IResult> SuggestScheduleAsync(
        Guid tenantId,
        Guid id,
        SuggestProjectScheduleRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new SuggestProjectScheduleQuery(tenantId, id, request), cancellationToken));

    private static async Task<IResult> PreviewScheduleAsync(
        Guid tenantId,
        Guid id,
        SaveProjectScheduleRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new PreviewProjectScheduleQuery(tenantId, id, request), cancellationToken));

    private static async Task<IResult> SetScheduleBaselineAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SetScheduleBaselineCommand(tenantId, id, RequireVersion(httpContext)), cancellationToken));

    private static async Task<IResult> SetStoryDependenciesAsync(
        Guid tenantId,
        Guid id,
        Guid storyId,
        SetStoryDependenciesRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SetStoryDependenciesCommand(tenantId, id, storyId, RequireVersion(httpContext), request), cancellationToken));

    private static async Task<IResult> GetBillingAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectBillingQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> GetProfitabilityAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectProfitabilityQuery(tenantId, id), cancellationToken));

    /// <summary>Reemplaza el día de corte, la empresa y la cuenta y devuelve el plan de cobro con 200. El <c>If-Match</c> es la versión de los
    /// ajustes (el 0 vale: sin fila), la misma del equipo.</summary>
    private static async Task<IResult> UpdateBillingSettingsAsync(
        Guid tenantId,
        Guid id,
        UpdateProjectBillingSettingsRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new UpdateProjectBillingSettingsCommand(
                tenantId,
                id,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Accepted, TeamIfMatchRequired),
                request),
            cancellationToken));

    private static async Task<IResult> GetTeamAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectTeamQuery(tenantId, id), cancellationToken));

    // from y to son DateOnly? (un valor mal escrito es un 400 del binding, como en los demás listados con fechas); state es un texto para que
    // un nombre desconocido sea 422 validation.failed en `state` y no un 400.
    private static async Task<IResult> ListProjectTimeEntriesAsync(
        Guid tenantId,
        Guid id,
        DateOnly? from,
        DateOnly? to,
        Guid? memberId,
        string? state,
        int? page,
        int? pageSize,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListProjectTimeEntriesQuery(tenantId, id, from, to, memberId, state, page, pageSize), cancellationToken));

    /// <summary>Aparta horas del cobro o las vuelve a poner. Responde 204 sin cuerpo: la pantalla está en una lista filtrada y paginada que sólo ella
    /// conoce, y la vuelve a pedir.</summary>
    private static async Task<IResult> SetTimeEntriesBillableAsync(
        Guid tenantId, Guid id, SetTimeEntriesBillableRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new SetTimeEntriesBillableCommand(tenantId, id, request), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>Reemplaza el equipo con el <c>If-Match</c> de la versión de los ajustes de cobro (428 sin él, antes del handler; el 0 vale: sin fila
    /// es la versión que <c>GET …/billing</c> anuncia) y devuelve el equipo guardado con 200, el mismo cuerpo del <c>GET</c>.</summary>
    private static async Task<IResult> ReplaceTeamAsync(
        Guid tenantId,
        Guid id,
        ReplaceProjectTeamRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ReplaceProjectTeamCommand(
                tenantId,
                id,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Accepted, TeamIfMatchRequired),
                request),
            cancellationToken));

    /// <summary>Crea el borrador de cobro por horas y lo devuelve con 201; <c>Location</c> apunta a su lectura.</summary>
    private static async Task<IResult> CreateChargeDraftAsync(
        Guid tenantId, Guid id, CreateProjectChargeDraftRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var detail = await dispatcher.SendAsync(new CreateProjectChargeDraftCommand(tenantId, id, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/charges/{detail.Charge.Id}", detail);
    }

    private static async Task<IResult> GetChargeAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectChargeQuery(tenantId, id, chargeId), cancellationToken));

    /// <summary>Reemplaza las horas desmarcadas del borrador, con el <c>If-Match</c> de la versión del cobro (428 sin él, antes del handler), y
    /// devuelve el detalle con 200.</summary>
    private static async Task<IResult> SetChargeLinesAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        SetProjectChargeLinesRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SetProjectChargeLinesCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    private static async Task<IResult> ConfirmChargeAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ConfirmProjectChargeCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired)),
            cancellationToken));

    private static async Task<IResult> DeleteChargeDraftAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new DeleteProjectChargeDraftCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired)),
            cancellationToken));

    /// <summary>Marca un hito (cualquier disparador) y devuelve su cobro con 201. El <c>Location</c> es el plan de cobro (<c>GET …/billing</c>), que ya
    /// lista el cobro nuevo (D-14 de la 633).</summary>
    private static async Task<IResult> ChargeMilestoneAsync(
        Guid tenantId, Guid id, Guid milestoneId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var charge = await dispatcher.SendAsync(new ChargeProjectMilestoneCommand(tenantId, id, milestoneId), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/billing", charge);
    }

    /// <summary>Marca el soporte posterior y devuelve su cobro con 201, igual que un hito.</summary>
    private static async Task<IResult> ChargeSupportAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var charge = await dispatcher.SendAsync(new ChargeProjectSupportCommand(tenantId, id), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/billing", charge);
    }

    /// <summary>Anula un hito que sigue pendiente y devuelve su cobro anulado con 200: es lo que queda en el historial.</summary>
    private static async Task<IResult> VoidMilestoneAsync(
        Guid tenantId, Guid id, Guid milestoneId, VoidProjectChargeRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new VoidProjectMilestoneCommand(tenantId, id, milestoneId, request), cancellationToken));

    /// <summary>Quita la exigencia del anticipo con su motivo y responde 204 sin cuerpo: devolver el tablero se lo mostraría a quien cobra y no tiene
    /// <c>projects.read</c>.</summary>
    private static async Task<IResult> WaiveAdvanceAsync(
        Guid tenantId, Guid id, WaiveProjectAdvanceRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new WaiveProjectAdvanceCommand(tenantId, id, request), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetPreInvoicePdfAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var file = await dispatcher.QueryAsync(new GetProjectPreInvoicePdfQuery(tenantId, id, chargeId), cancellationToken);
        return Results.File(file.Content, "application/pdf", file.FileName);
    }

    private static async Task<IResult> GeneratePreInvoiceAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new GenerateProjectPreInvoiceCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired)),
            cancellationToken));

    private static async Task<IResult> SendPreInvoiceAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        SendProjectPreInvoiceRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SendProjectPreInvoiceCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    private static async Task<IResult> RespondPreInvoiceAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        RespondProjectPreInvoiceRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RespondProjectPreInvoiceCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    private static async Task<IResult> VoidPreInvoiceAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        VoidProjectChargeRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new VoidProjectPreInvoiceCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    /// <summary>Anula un cobro con el <c>If-Match</c> de su versión (428 sin él, antes del handler) y devuelve el cobro anulado con 200.</summary>
    private static async Task<IResult> VoidChargeAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        VoidProjectChargeRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new VoidProjectChargeCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    /// <summary>Escribe o corrige la factura hecha por fuera, con el <c>If-Match</c> de la versión del cobro (428 sin él, antes del handler), y
    /// devuelve el cobro con 200.</summary>
    private static async Task<IResult> SetChargeInvoiceAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        SetProjectChargeInvoiceRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SetProjectChargeInvoiceCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    /// <summary>Marca o corrige el pago, con el <c>If-Match</c> de la versión del cobro, y devuelve el cobro con 200.</summary>
    private static async Task<IResult> SetChargePaymentAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        SetProjectChargePaymentRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SetProjectChargePaymentCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    /// <summary>Quita la factura escrita a mano con su motivo en el cuerpo y el <c>If-Match</c> de la versión del cobro, y devuelve el cobro con
    /// 200. El <c>[FromBody]</c> es explícito porque las minimal APIs no infieren el cuerpo de un <c>DELETE</c>.</summary>
    private static async Task<IResult> RemoveChargeInvoiceAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        [FromBody] RemoveProjectChargeInvoiceRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RemoveProjectChargeInvoiceCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    /// <summary>Quita el pago, sin cuerpo y con el <c>If-Match</c> de la versión del cobro, y devuelve el cobro con 200.</summary>
    private static async Task<IResult> RemoveChargePaymentAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RemoveProjectChargePaymentCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired)),
            cancellationToken));

    private static async Task<IResult> CreateOutOfScopeChargeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var detail = await dispatcher.SendAsync(new CreateOutOfScopeChargeCommand(tenantId, id), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/charges/{detail.Charge.Id}", detail);
    }

    private static async Task<IResult> ListClientPurchaseOrdersAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListClientPurchaseOrdersQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> OpenClientPurchaseOrderUploadAsync(
        Guid tenantId,
        Guid id,
        OpenClientPurchaseOrderUploadRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var session = await dispatcher.SendAsync(new OpenClientPurchaseOrderUploadCommand(tenantId, id, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/purchase-orders", session);
    }

    private static async Task<IResult> CreateClientPurchaseOrderAsync(
        Guid tenantId, Guid id, CreateClientPurchaseOrderRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var order = await dispatcher.SendAsync(new CreateClientPurchaseOrderCommand(tenantId, id, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/purchase-orders/{order.Id}", order);
    }

    private static async Task<IResult> VoidClientPurchaseOrderAsync(
        Guid tenantId,
        Guid id,
        Guid poId,
        VoidClientPurchaseOrderRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new VoidClientPurchaseOrderCommand(tenantId, id, poId, request), cancellationToken));

    private static async Task<IResult> DownloadClientPurchaseOrderAsync(
        Guid tenantId, Guid id, Guid poId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetClientPurchaseOrderDownloadQuery(tenantId, id, poId), cancellationToken));

    private static async Task<IResult> SetChargePurchaseOrderAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        SetProjectChargePurchaseOrderRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SetProjectChargePurchaseOrderCommand(
                tenantId,
                id,
                chargeId,
                IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, ChargeIfMatchRequired),
                request),
            cancellationToken));

    private static async Task<IResult> GetStoryAsync(
        Guid tenantId, Guid id, Guid storyId, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Ok(httpContext, await dispatcher.QueryAsync(new GetProjectStoryQuery(tenantId, id, storyId), cancellationToken));

    private static async Task<IResult> UpdateStoryAsync(
        Guid tenantId,
        Guid id,
        Guid storyId,
        UpdateProjectStoryRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Ok(
            httpContext,
            await dispatcher.SendAsync(
                new UpdateProjectStoryCommand(tenantId, id, storyId, RequireVersion(httpContext), request),
                cancellationToken));

    private static async Task<IResult> MoveStoryAsync(
        Guid tenantId,
        Guid id,
        Guid storyId,
        MoveProjectStoryRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Ok(
            httpContext,
            await dispatcher.SendAsync(
                new MoveProjectStoryCommand(tenantId, id, storyId, RequireVersion(httpContext), request),
                cancellationToken));

    /// <summary>Crea una historia y devuelve su detalle con la versión nueva: la pantalla abre el panel de la historia recién creada y manda el
    /// siguiente <c>If-Match</c> con la versión del cuerpo (la SPA no lee el <c>ETag</c> por CORS), sin releer el tablero. <c>ServiceTypeId</c>
    /// es obligatorio en todo proyecto; en uno en blanco, si falta, toma el tipo por defecto de la configuración.</summary>
    private static async Task<IResult> CreateStoryAsync(
        Guid tenantId,
        Guid id,
        CreateProjectStoryRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var created = await dispatcher.SendAsync(
            new CreateProjectStoryCommand(tenantId, id, RequireVersion(httpContext), request),
            cancellationToken);
        httpContext.Response.Headers.ETag = $"\"{created.Version}\"";
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}/stories/{created.Story.Id}", created.Story);
    }

    /// <summary>Borra una historia y devuelve el tablero entero, no un 204: la pantalla que borra es el tablero y necesita la versión nueva
    /// (la SPA la lee del cuerpo, no del <c>ETag</c>), el <c>outOfScopeCount</c> recalculado y las historias que quedan, sin un segundo
    /// viaje.</summary>
    private static async Task<IResult> DeleteStoryAsync(
        Guid tenantId, Guid id, Guid storyId, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new DeleteProjectStoryCommand(tenantId, id, storyId, RequireVersion(httpContext)), cancellationToken));

    /// <summary>Crea una épica y devuelve el tablero entero: la pantalla que gestiona épicas es el tablero y necesita la versión nueva (la SPA
    /// la lee del cuerpo, no del <c>ETag</c>) y las épicas en orden, que es lo que repinta, sin un segundo viaje.</summary>
    private static async Task<IResult> CreateEpicAsync(
        Guid tenantId,
        Guid id,
        ProjectEpicWriteRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var board = await dispatcher.SendAsync(
            new CreateProjectEpicCommand(tenantId, id, RequireVersion(httpContext), request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}", board);
    }

    /// <summary>Agrega una fase opcional que el cliente no aceptó (el id va en la ruta; el cuerpo, opcional, sólo dice cómo se suma su hito al
    /// plan de pagos, tarjeta 670: el frontend que no lo manda sigue funcionando) y devuelve el tablero entero con su
    /// <c>Location</c>, por la misma razón que crear una épica: la pantalla repinta épicas, historias, <c>availableOptionalPhases</c> y la
    /// versión nueva sin un segundo viaje.</summary>
    private static async Task<IResult> AddOptionalPhaseAsync(
        Guid tenantId,
        Guid id,
        Guid phaseId,
        AddProjectOptionalPhaseRequest? request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var board = await dispatcher.SendAsync(
            new AddProjectOptionalPhaseCommand(tenantId, id, phaseId, RequireVersion(httpContext), request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}", board);
    }

    /// <summary>Cambia el nombre y el responsable y devuelve el tablero entero, que es la pantalla que edita.</summary>
    private static async Task<IResult> UpdateAsync(
        Guid tenantId,
        Guid id,
        UpdateProjectRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new UpdateProjectCommand(tenantId, id, RequireVersion(httpContext), request), cancellationToken));

    /// <summary>Pausa el proyecto (sin cuerpo: el id va en la ruta) y devuelve el tablero entero con 200: no crea un recurso, y la pantalla que
    /// pausa es el tablero, que repinta estado, <c>pausedAt</c>, <c>pausedByName</c>, <c>allowedActions</c> y la versión nueva sin un
    /// segundo viaje.</summary>
    private static async Task<IResult> PauseAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new PauseProjectCommand(tenantId, id, RequireVersion(httpContext)), cancellationToken));

    /// <summary>Reanuda el proyecto pausado y devuelve el tablero entero con 200, por la misma razón que pausarlo.</summary>
    private static async Task<IResult> ResumeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ResumeProjectCommand(tenantId, id, RequireVersion(httpContext)), cancellationToken));

    /// <summary>Cierra el proyecto y devuelve el tablero entero con 200, como pausarlo: la pantalla que cierra es el tablero.</summary>
    private static async Task<IResult> CloseAsync(
        Guid tenantId,
        Guid id,
        CloseProjectRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new CloseProjectCommand(tenantId, id, RequireVersion(httpContext), request), cancellationToken));

    /// <summary>Cancela el proyecto y devuelve el tablero entero con 200.</summary>
    private static async Task<IResult> CancelAsync(
        Guid tenantId,
        Guid id,
        CancelProjectRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new CancelProjectCommand(tenantId, id, RequireVersion(httpContext), request), cancellationToken));

    /// <summary>Reabre el proyecto terminado (sin cuerpo) y devuelve el tablero entero con 200.</summary>
    private static async Task<IResult> ReopenAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ReopenProjectCommand(tenantId, id, RequireVersion(httpContext)), cancellationToken));

    /// <summary>Renombra una épica y devuelve el tablero entero, por la misma razón que crearla.</summary>
    private static async Task<IResult> RenameEpicAsync(
        Guid tenantId,
        Guid id,
        Guid epicId,
        ProjectEpicWriteRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RenameProjectEpicCommand(tenantId, id, epicId, RequireVersion(httpContext), request),
            cancellationToken));

    /// <summary>Registra la entrega de la fase de una épica y devuelve el tablero con 200: no nace un recurso aparte, y la pantalla que la
    /// registra es el tablero. Sin <c>ETag</c>, como pausar.</summary>
    private static async Task<IResult> RecordEpicDeliveryAsync(
        Guid tenantId,
        Guid id,
        Guid epicId,
        RecordEpicDeliveryRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RecordEpicDeliveryCommand(tenantId, id, epicId, RequireVersion(httpContext), request),
            cancellationToken));

    /// <summary>Revierte la entrega (sin cuerpo) y devuelve el tablero con 200.</summary>
    private static async Task<IResult> RevertEpicDeliveryAsync(
        Guid tenantId,
        Guid id,
        Guid epicId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RevertEpicDeliveryCommand(tenantId, id, epicId, RequireVersion(httpContext)), cancellationToken));

    /// <summary>La versión del proyecto va en el <c>ETag</c> y también en el cuerpo (<c>ProjectStoryDetailDto.Version</c>): la SPA es de otro
    /// origen y la política CORS no expone el <c>ETag</c>, así que el panel lee la del cuerpo para mandar el siguiente <c>If-Match</c> sin
    /// releer el tablero.</summary>
    private static IResult Ok(HttpContext httpContext, ProjectStoryResult result)
    {
        httpContext.Response.Headers.ETag = $"\"{result.Version}\"";
        return Results.Ok(result.Story);
    }

    private static async Task<IResult> GetQuotedScopeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectQuotedScopeQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> ListMembersAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectMembersQuery(tenantId), cancellationToken));

    private static async Task<IResult> GetProjectPreviewAsync(
        Guid tenantId, Guid quotationId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectQuotationPreviewQuery(tenantId, quotationId), cancellationToken));

    private static async Task<IResult> CreateBlankAsync(
        Guid tenantId, CreateBlankProjectRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var created = await dispatcher.SendAsync(new CreateBlankProjectCommand(tenantId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{created.Id}", created);
    }

    private static async Task<IResult> CreateFromQuotationAsync(
        Guid tenantId, CreateProjectFromQuotationRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var created = await dispatcher.SendAsync(new CreateProjectFromQuotationCommand(tenantId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/{created.Id}", created);
    }

    private static async Task<IResult> ListScopeTemplatesAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListScopeTemplatesQuery(tenantId), cancellationToken));

    private static async Task<IResult> GetScopeTemplateAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetScopeTemplateQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> CreateScopeTemplateAsync(
        Guid tenantId, ScopeTemplateWriteRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var created = await dispatcher.SendAsync(new CreateScopeTemplateCommand(tenantId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/scope-templates/{created.Id}", created);
    }

    private static async Task<IResult> UpdateScopeTemplateAsync(
        Guid tenantId, Guid id, ScopeTemplateWriteRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new UpdateScopeTemplateCommand(tenantId, id, request), cancellationToken));

    private static async Task<IResult> DeleteScopeTemplateAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new DeleteScopeTemplateCommand(tenantId, id), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListServiceTypesAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListServiceTypesQuery(tenantId), cancellationToken));

    private static async Task<IResult> CreateServiceTypeAsync(
        Guid tenantId, ServiceTypeWriteRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var created = await dispatcher.SendAsync(new CreateServiceTypeCommand(tenantId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/service-types/{created.Id}", created);
    }

    private static async Task<IResult> UpdateServiceTypeAsync(
        Guid tenantId, Guid id, ServiceTypeWriteRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new UpdateServiceTypeCommand(tenantId, id, request), cancellationToken));

    private static async Task<IResult> ArchiveServiceTypeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ArchiveServiceTypeCommand(tenantId, id), cancellationToken));

    private static async Task<IResult> RestoreServiceTypeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new RestoreServiceTypeCommand(tenantId, id), cancellationToken));

    private static async Task<IResult> ListRolesAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectRolesQuery(tenantId), cancellationToken));

    private static async Task<IResult> ReplaceRolesAsync(
        Guid tenantId, ReplaceProjectRolesRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ReplaceProjectRolesCommand(tenantId, request), cancellationToken));

    private static async Task<IResult> ListRoleCostsAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectRoleCostsQuery(tenantId), cancellationToken));

    private static async Task<IResult> SetRoleCostAsync(
        Guid tenantId, Guid roleId, SetProjectRoleCostRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new SetProjectRoleCostCommand(tenantId, roleId, request), cancellationToken));
}
