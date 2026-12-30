namespace Modules.Notifications.Domain;

/// <summary>
/// Spec 2026-11-22 §6: what a bell entry is about. Travels by name and is stored by name; the screen owns the texts, so a kind it does
/// not know (a newer backend) is drawn generically.
/// </summary>
public enum InAppNotificationKind
{
    ConversationAssigned,
    ExportReady,
    ExportFailed,
    SupportCustomerReplied,
    SupportTicketUnassigned,
    WholesaleOrderPendingApproval,
    ServiceChargesOverdue,
    SupportTaskAssigned,
    SupportTicketAssigned,
    HrMedicalExamsDue,
    HrExitExamRequired,
    ServicePriceReviewsDue,
    HrBirthdays,
    WmsInventoryEventStopped,

    // Spec WMS 2026-11-28 §4.4: lo que le pasa a la tarea de un operario. Se guardan por nombre (varchar(64), sin CHECK): sin migración.
    WmsTaskAssigned,
    WmsTaskUnassigned,
    WmsTaskUrgent,

    // Spec Payroll 2026-12-14: lo que le pasa a una solicitud (vacaciones, licencia o incapacidad). Cuatro tipos y no uno con «outcome»,
    // como WMS: la pantalla elige el texto por tipo. Se guardan por nombre (varchar(64), sin CHECK): sin migración.
    PayrollLeaveRequestSubmitted,
    PayrollLeaveRequestApproved,
    PayrollLeaveRequestRejected,
    PayrollLeaveRequestAnnulled,

    // Spec 2026-12-15 (Proyectos, rebanada 2): el estimador pasó el alcance de una cotización de proyecto a precio y el líder se entera.
    // Se guarda por nombre (varchar(64), sin CHECK): sin migración.
    ProjectQuotationScopeSubmitted,

    // Spec 2026-12-20 (Proyectos, rebanada 8): el cronómetro de una persona lleva 8 horas corriendo y se le avisa una vez, sin detenerlo.
    // Se guarda por nombre (varchar(64), sin CHECK): sin migración.
    ProjectTimerRunningLong,

    // Spec 2026-12-22 (Proyectos, tarjeta 641): un hito por fecha, o el de una fase entregada (tarjeta 802), quedó listo para cobrar y se
    // avisa a quien administra los cobros.
    // Se guarda por nombre (varchar(64), sin CHECK): sin migración. Va al final del enum.
    ProjectMilestoneDue,

    // Spec 2026-12-23 (Proyectos, tarjeta 653): el borrador del corte mensual quedó listo y se avisa a quien administra los cobros.
    // Se guarda por nombre (varchar(64), sin CHECK): sin migración. Va al final del enum.
    ProjectCutReady,

    // Tarjeta 790: las horas de un proyecto cruzaron un umbral (desde el 75 % o por encima del 100 % de lo estimado) y se avisa a su
    // responsable. Se guardan por nombre (varchar(64), sin CHECK): sin migración. Van al final del enum.
    ProjectHoursAtRisk,
    ProjectHoursOver,

    // Spec 792 (Proyectos): el cliente pidió cambios o rechazó la cotización desde el enlace y se avisa al líder.
    // Se guarda por nombre (varchar(64), sin CHECK): sin migración. Va al final del enum.
    ProjectQuotationClientResponded,

    // Spec 796 (Proyectos): la cotización enviada lleva el plazo sin respuesta, o está por vencer sin aprobar, y se avisa al líder.
    // Se guardan por nombre (varchar(64), sin CHECK): sin migración. Van al final del enum.
    ProjectQuotationAwaitingReply,
    ProjectQuotationExpiring,

    // Tarjeta 806 (Proyectos): al plazo de soporte de un proyecto cerrado le quedan siete días o menos y se avisa a su responsable.
    // Se guarda por nombre (varchar(64), sin CHECK): sin migración. Va al final del enum.
    ProjectSupportEnding,

    // Tarjeta 943: el mayorista aprobó la orden de compra y quedó confirmada; se avisa a quien la creó.
    // Se guarda por nombre (varchar(64), sin CHECK): sin migración. Va al final del enum.
    WholesaleOrderApproved,
}
