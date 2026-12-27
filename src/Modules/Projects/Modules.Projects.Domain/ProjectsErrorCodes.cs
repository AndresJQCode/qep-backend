namespace Modules.Projects.Domain;

/// <summary>Los códigos 422 del módulo, literales del contrato de la tarjeta 487. <c>ApiExceptionHandler</c> los responde tal cual.</summary>
public static class ProjectsErrorCodes
{
    public const string RoleNameTaken = "projects.role.name_taken";

    /// <summary>El rol de la ruta no existe en la empresa (tarjeta 672).</summary>
    public const string RoleNotFound = "projects.role.not_found";

    public const string ServiceTypeNameTaken = "projects.service_type.name_taken";

    public const string ServiceTypeVariantInvalid = "projects.service_type.variant_invalid";

    public const string QuotationNotApproved = "projects.project.quotation_not_approved";

    public const string ResponsibleNotEligible = "projects.project.responsible_not_eligible";

    /// <summary>Lo usan Application (la comprobación previa) e Infrastructure (el índice único de la carrera).</summary>
    public const string QuotationHasProject = "projects.project.quotation_has_project";

    public const string PhaseNotOptional = "projects.project.phase_not_optional";

    /// <summary>Lo usa Application (el 409 de agregar dos veces la misma fase opcional); el dominio sólo lanza 422.</summary>
    public const string PhaseAlreadyAdded = "projects.project.phase_already_added";

    /// <summary>Toda escritura del tablero (y, desde la rebanada 7, del tiempo) sobre un proyecto pausado.</summary>
    public const string ProjectPaused = "projects.project.paused";

    public const string AlreadyPaused = "projects.project.already_paused";

    public const string NotPaused = "projects.project.not_paused";

    /// <summary>409 (lo da Application) al escribir trabajo sobre un proyecto cerrado o cancelado; el agregado lo repite como red.</summary>
    public const string ProjectFinished = "projects.project.finished";

    /// <summary>409: cerrar, cancelar, reabrir, pausar o reanudar desde un estado que no lo admite.</summary>
    public const string InvalidTransition = "projects.project.invalid_transition";

    /// <summary>422: cerrar con historias sin hacer.</summary>
    public const string StoriesOpen = "projects.project.stories_open";

    /// <summary>422: cerrar con un cronómetro corriendo.</summary>
    public const string TimerRunning = "projects.project.timer_running";

    public const string CustomerRequired = "projects.project.customer_required";

    /// <summary>Lo usan Application (la consulta previa del cliente) e Infrastructure (la carrera con el borrado del cliente).</summary>
    public const string CustomerNotFound = "projects.project.customer_not_found";

    public const string StoryAssigneeNotEligible = "projects.story.assignee_not_eligible";

    public const string StoryEpicNotFound = "projects.story.epic_not_found";

    public const string StoryServiceTypeRequired = "projects.story.service_type_required";

    public const string StoryServiceTypeNotFound = "projects.story.service_type_not_found";

    public const string StoryFromQuotedScope = "projects.story.from_quoted_scope";

    public const string StoryHasTime = "projects.story.has_time";

    /// <summary>La fecha de un registro de tiempo es posterior a «hoy» en la zona del tenant.</summary>
    public const string TimeEntryFutureDate = "projects.time_entry.future_date";

    /// <summary>422: el registro de tiempo ya lo reclama un cobro confirmado, facturado o pagado (tarjeta 647). No se edita, no se borra y no se
    /// aparta como no facturable; tampoco con <c>projects.manage</c>.</summary>
    public const string TimeEntryBilled = "projects.time_entry.billed";

    /// <summary>409: el hito o el soporte ya tiene un cobro vivo (no anulado). Lo usan Application (la comprobación bajo candado) e
    /// Infrastructure (los índices únicos parciales de la carrera).</summary>
    public const string ChargeMilestoneAlreadyCharged = "projects.charge.milestone_already_charged";

    public const string ChargeInvoiced = "projects.charge.invoiced";

    public const string ChargePaid = "projects.charge.paid";

    public const string ChargeAlreadyVoided = "projects.charge.already_voided";

    /// <summary>Facturar un cobro que no está <c>Confirmed</c> (en borrador o anulado).</summary>
    public const string ChargeNotConfirmed = "projects.charge.not_confirmed";

    /// <summary>Pagar o quitar la factura de un cobro que no está facturado.</summary>
    public const string ChargeNotInvoiced = "projects.charge.not_invoiced";

    /// <summary>Tocar a mano una factura que vino de la factura electrónica de QEP.</summary>
    public const string ChargeInvoiceElectronic = "projects.charge.invoice_electronic";

    /// <summary>Quitar el pago de un anticipo que algún cobro vigente ya descontó (tarjeta 655).</summary>
    public const string ChargeAdvanceApplied = "projects.charge.advance_applied";

    /// <summary>Mover una historia a «En progreso» mientras el proyecto espera el anticipo (tarjeta 638). Marca el campo <c>Column</c>.</summary>
    public const string AdvanceUnpaid = "projects.project.advance_unpaid";

    /// <summary>Quitar la exigencia del anticipo de un proyecto que no la espera: en blanco, sin la exigencia, ya pagado o ya quitada. Lo usan
    /// Application y Infrastructure (la llave primaria de la carrera).</summary>
    public const string AdvanceNotPending = "projects.project.advance_not_pending";

    /// <summary>Un rol del equipo que no existe en la empresa, o que está archivado y ni se cotizó en el proyecto ni esa persona lo tenía (tarjeta 645).
    /// Marca <c>Members[i].RoleId</c>. Un rol inexistente, de otra empresa o archivado nuevo dan el mismo código y no se distinguen.</summary>
    public const string TeamRoleInvalid = "projects.team.role_invalid";

    /// <summary>Una persona del equipo que no puede estar: ni trabaja en proyectos, ni ya está en el equipo, ni registró tiempo aquí (tarjeta 645).
    /// Marca <c>Members[i].MemberId</c>.</summary>
    public const string TeamMemberNotEligible = "projects.team.member_not_eligible";

    /// <summary>409: el proyecto ya tiene un borrador de cobro abierto (tarjeta 650). Lo usan Application (bajo el candado, con el
    /// <c>chargeId</c>) e Infrastructure (el índice de la carrera).</summary>
    public const string ChargeDraftOpen = "projects.charge.draft_open";

    /// <summary>422: la empresa o la cuenta de cobro no sirven (tarjeta 650). Lo usan Application (la consulta de la empresa) e Infrastructure
    /// (la carrera con el borrado de la empresa).</summary>
    public const string BillingCompanyInvalid = "projects.billing.company_invalid";

    /// <summary>422: en un proyecto con cotización la empresa y la cuenta son las de la cotización (tarjeta 650).</summary>
    public const string BillingFromQuotation = "projects.billing.from_quotation";

    /// <summary>422: la operación es de los proyectos por lo ejecutado y éste es por cotización.</summary>
    public const string ChargeModeInvalid = "projects.charge.mode_invalid";

    /// <summary>422: falta la empresa que factura, o se quiso quitar la que ya estaba elegida.</summary>
    public const string ChargeCompanyRequired = "projects.charge.company_required";

    /// <summary>422: no hay ninguna hora facturable sin cobrar hasta esa fecha.</summary>
    public const string ChargeNothingToBill = "projects.charge.nothing_to_bill";

    /// <summary>422: se quiso desmarcar, confirmar o borrar un cobro que no es un borrador (tarjeta 651).</summary>
    public const string ChargeNotDraft = "projects.charge.not_draft";

    /// <summary>422: un borrador sin líneas incluidas no se confirma (tarjeta 651).</summary>
    public const string ChargeEmpty = "projects.charge.empty";

    /// <summary>422 en la consola: responder o anular sin una prefactura que lo admita (tarjeta 658). 409 en la página pública, con un mensaje
    /// que no dice por qué (tarjeta 662).</summary>
    public const string PreInvoiceClosed = "projects.pre_invoice.closed";

    /// <summary>422: generar una prefactura en un proyecto sin la opción activa (tarjeta 658).</summary>
    public const string PreInvoiceNotEnabled = "projects.pre_invoice.not_enabled";

    /// <summary>422: generar una prefactura cuando el cobro ya tiene una vigente (tarjeta 658).</summary>
    public const string PreInvoiceAlreadyGenerated = "projects.pre_invoice.already_generated";

    /// <summary>422: enviar la prefactura a un cliente sin correo (tarjeta 659).</summary>
    public const string PreInvoiceCustomerEmailRequired = "projects.pre_invoice.customer_email_required";

    /// <summary>422: enviar una prefactura sin cuenta a la que transferir (tarjeta 659).</summary>
    public const string PreInvoiceBillingAccountRequired = "projects.pre_invoice.billing_account_required";

    /// <summary>502: el proveedor rechazó el correo de la prefactura; el envío se deshizo (tarjeta 659).</summary>
    public const string PreInvoiceEmailFailed = "projects.pre_invoice.email_failed";

    /// <summary>409: enviar una prefactura mientras otro envío del mismo cobro sigue en curso (tarjeta 872). La versión que trae quien llama está
    /// al día: no hay nada que releer, hay que esperar.</summary>
    public const string PreInvoiceSendInProgress = "projects.pre_invoice.send_in_progress";

    /// <summary>422: facturar sin prefactura aceptada en un proyecto que la pide (tarjeta 658).</summary>
    public const string ChargePreInvoiceNotAccepted = "projects.charge.pre_invoice_not_accepted";

    /// <summary>404: el cobro existe pero nunca tuvo prefactura; no hay PDF que bajar (tarjeta 660). En la página pública, cualquier enlace que
    /// no lleve a una: reemplazado, de otra empresa o inventado, con el mismo mensaje sin ids (tarjeta 662).</summary>
    public const string PreInvoiceNotFound = "projects.pre_invoice.not_found";

    /// <summary>502: `qcode-pdf` no devolvió el PDF de la prefactura (tarjeta 660).</summary>
    public const string PreInvoicePdfRenderFailed = "projects.pre_invoice.pdf_render_failed";

    /// <summary>422: el proyecto exige orden de compra y el cobro no tiene una vigente (tarjeta 664).</summary>
    public const string ChargePurchaseOrderRequired = "projects.charge.purchase_order_required";

    /// <summary>422: el archivo de la orden falta o no sirve. Un id ajeno da el mismo código: no dice de quién es.</summary>
    public const string PurchaseOrderFileInvalid = "projects.purchase_order.file_invalid";

    /// <summary>422: el cobro o el hito ya lo cubre otra orden vigente.</summary>
    public const string PurchaseOrderAlreadyCovered = "projects.purchase_order.already_covered";

    public const string PurchaseOrderAlreadyVoided = "projects.purchase_order.already_voided";

    public const string PurchaseOrderNotFound = "projects.purchase_order.not_found";

    /// <summary>422: las dependencias pedidas cierran un ciclo (tarjeta 786). Marca cada <c>DependsOnStoryIds[i]</c> culpable.</summary>
    public const string ScheduleDependencyCycle = "projects.schedule.dependency_cycle";

    /// <summary>422: entregar una fase con historias abiertas, sin historias, o una fase de la cotización sin historias cotizadas que cuenten
    /// (tarjeta 802). Desde la 832 cuentan las cotizadas que nacieron en la fase estén donde estén.</summary>
    public const string EpicStoriesOpen = "projects.epic.stories_open";

    /// <summary>409 al entregar dos veces (lo da Application) y 422 del agregado al meter una historia dentro del alcance en una fase
    /// entregada (tarjeta 802), salvo la que nació en ella y está hecha, que vuelve (tarjeta 832).</summary>
    public const string EpicAlreadyDelivered = "projects.epic.already_delivered";

    /// <summary>409: revertir una entrega cuyo hito tiene un cobro vivo (tarjeta 802).</summary>
    public const string EpicDeliveryCharged = "projects.epic.delivery_charged";

    /// <summary>422: fijar la línea base sin ninguna historia con fecha de inicio y fecha objetivo (tarjeta 788).</summary>
    public const string ScheduleNothingScheduled = "projects.schedule.nothing_scheduled";

    public const string ValidationFailed = "validation.failed";
}
