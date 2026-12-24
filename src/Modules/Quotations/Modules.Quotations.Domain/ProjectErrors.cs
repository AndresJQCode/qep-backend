namespace Modules.Quotations.Domain;

/// <summary>Los códigos de contrato de las cotizaciones y los pedidos de proyecto (spec 2026-11-26 §6.7). Son 422, salvo los del
/// enlace de aprobación y el correo (spec 2026-12-15 de envío): <see cref="EmailFailed"/> es 502, <see cref="ApprovalNotFound"/> 404 y
/// <see cref="ApprovalClosed"/> 409; los mapea <c>ApiExceptionHandler</c> por el tipo de excepción, no por el código.</summary>
public static class ProjectErrors
{
    /// <summary>Enviar la cotización a un cliente sin correo en su ficha (422).</summary>
    public const string CustomerEmailRequired = "quotation.project.customer_email_required";

    /// <summary>El proveedor de correo rechazó el envío: la cotización vuelve a su estado y el enlace se revoca (502).</summary>
    public const string EmailFailed = "quotation.project.email_failed";

    /// <summary>El enlace de aprobación no existe, es de otra empresa, está mal formado o su empresa no sirve proyectos: un solo 404
    /// para todo (404).</summary>
    public const string ApprovalNotFound = "quotation.approval.not_found";

    /// <summary>El enlace de aprobación existe pero ya no está abierto: se editó, reenvió, anuló, venció o aprobó otra vía (409).</summary>
    public const string ApprovalClosed = "quotation.approval.closed";

    /// <summary>El servicio elegido no existe, está inactivo o no es un servicio.</summary>
    public const string ServiceInvalid = "quotation.project.service_invalid";

    /// <summary>Líneas mandadas a mano en una cotización de proyecto: salen del alcance.</summary>
    public const string ItemsNotAllowed = "quotation.project.items_not_allowed";

    /// <summary>Enviar o convertir sin servicio o sin precio.</summary>
    public const string Incomplete = "quotation.project.incomplete";

    /// <summary>Cambiar las líneas o los regalos de un pedido de proyecto.</summary>
    public const string ItemsLocked = "order.project.items_locked";

    /// <summary>Pasar a precio con huecos en el alcance; el 422 trae <c>missing</c> (spec 2026-12-15 §2).</summary>
    public const string ScopeIncomplete = "quotation.project.scope_incomplete";

    /// <summary>La acción no corresponde a la etapa o al estado de la cotización con plan.</summary>
    public const string StageInvalid = "quotation.project.stage_invalid";

    /// <summary>Una estimación nombra un rol que no existe, es de otra empresa o está archivado.</summary>
    public const string RoleInvalid = "quotation.project.role_invalid";

    /// <summary>El líder o el estimador no es una membresía activa de la empresa.</summary>
    public const string MemberInvalid = "quotation.project.member_invalid";

    /// <summary>Generar o listar las tareas de la cotización con el módulo de tareas (<c>support</c>) apagado (spec 2026-12-15).</summary>
    public const string TasksUnavailable = "quotation.project.tasks_unavailable";

    /// <summary>Un archivo del comentario no es de esta cotización, no está disponible o ya está en otro comentario.</summary>
    public const string CommentFileInvalid = "quotation.project.comment_file_invalid";

    /// <summary>Una ruta de cotizaciones de noviembre ante una cotización con plan (o al revés): el plan manda.</summary>
    public const string PlanRequired = "quotation.project.plan_required";

    /// <summary>El mensaje de <see cref="PlanRequired"/>: lo lanzan el agregado y la guarda de las rutas de noviembre.</summary>
    public const string PlanRequiredMessage =
        "Esta cotización es de proyecto con alcance en horas: úsala desde Proyectos.";

    /// <summary>Descargar un archivo que ningún comentario de esta cotización nombra (404).</summary>
    public const string CommentFileNotFound = "quotation.project.comment_file_not_found";

    /// <summary>Dejar la cotización lista con huecos en el precio; el 422 trae <c>missing</c> (spec 2026-12-15 de precio).</summary>
    public const string PricingIncomplete = "quotation.project.pricing_incomplete";

    /// <summary>Un tipo de servicio del precio no existe, es de otra empresa, está archivado o su variante no es un servicio
    /// activo.</summary>
    public const string ServiceTypeInvalid = "quotation.project.service_type_invalid";

    /// <summary>El mensaje de <see cref="ItemsLocked"/>: lo lanzan el agregado y la edición del pedido.</summary>
    public const string ItemsLockedMessage =
        "En un pedido de proyecto no puedes cambiar productos ni regalos. Para cambiar lo vendido, anula y cotiza de nuevo.";
}
