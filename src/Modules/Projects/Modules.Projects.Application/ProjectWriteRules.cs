using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Lo que comparten las dos altas de proyecto (desde cotización y en blanco) y su edición, con un solo texto: las reglas de validador del nombre y del
/// responsable, y el 422 del responsable que no puede trabajar en proyectos. Calco de <c>ProjectStoryRules.StoryTitle</c>.
/// </summary>
public static class ProjectWriteRules
{
    public static IRuleBuilderOptions<T, string?> ProjectName<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .NotEmpty().WithMessage("Escribe el nombre del proyecto.")
            .Must(name => name is null || name.Trim().Length <= Project.NameMaxLength)
            .WithMessage($"El nombre del proyecto admite hasta {Project.NameMaxLength} caracteres.")
            .WithoutNullCharacter("El nombre del proyecto tiene un carácter no permitido.");

    /// <summary>El motivo de anular un cobro, de quitar su factura y de quitar la exigencia del anticipo (tarjetas 633, 635 y 638): obligatorio y de
    /// hasta <see cref="ProjectCharge.ReasonMaxLength"/> caracteres, medido recortado (el mismo tope que <see cref="ProjectAdvanceWaiver.ReasonMaxLength"/>).
    /// Una sola regla y un solo texto para los tres validadores; la clave del 422 queda <c>reason</c>.</summary>
    public static IRuleBuilderOptions<T, string?> ChargeReason<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Reason(ProjectCharge.ReasonMaxLength);

    /// <summary>Un motivo obligatorio de hasta <paramref name="maxLength"/> caracteres, medido recortado.</summary>
    public static IRuleBuilderOptions<T, string?> Reason<T>(this IRuleBuilder<T, string?> rule, int maxLength) =>
        rule
            .NotEmpty().WithMessage("Escribe el motivo.")
            .Must(reason => reason is null || reason.Trim().Length <= maxLength)
            .WithMessage($"El motivo admite hasta {maxLength} caracteres.")
            .WithoutNullCharacter("El motivo tiene un carácter no permitido.");

    /// <summary>Una nota opcional de hasta <paramref name="maxLength"/> caracteres, medida recortada.</summary>
    public static IRuleBuilderOptions<T, string?> OptionalNote<T>(this IRuleBuilder<T, string?> rule, int maxLength) =>
        rule
            .Must(note => note is null || note.Trim().Length <= maxLength)
            .WithMessage($"La nota admite hasta {maxLength} caracteres.")
            .WithoutNullCharacter("La nota tiene un carácter no permitido.");

    /// <summary>Rechaza el carácter NUL, que PostgreSQL no guarda en un texto (sin esta regla el guardado falla y la persona ve un 500). Deja pasar
    /// <c>null</c> y mira el texto sin recortar. Se encadena al final de la regla del campo, nunca en un <c>RuleFor</c> aparte: ese agregaría una
    /// línea a <c>ValidationErrorKeys.snapshot.txt</c>. Una nota o un motivo con salto de línea sigue siendo válido (tarjeta 687).</summary>
    public static IRuleBuilderOptions<T, string?> WithoutNullCharacter<T>(this IRuleBuilder<T, string?> rule, string message) =>
        rule
            .Must(text => text is null || !text.Contains('\0', StringComparison.Ordinal))
            .WithMessage(message);

    public static IRuleBuilderOptions<T, Guid?> ResponsibleMember<T>(this IRuleBuilder<T, Guid?> rule) =>
        rule
            .Must(id => id is { } value && value != Guid.Empty)
            .WithMessage("Elige el responsable del proyecto.");

    /// <summary>El número de la orden de compra del cliente ya lo usa otra vigente del proyecto (tarjeta 664): el mismo 422 en el escritor, que
    /// lo mira bajo candado, y en la unidad de trabajo, donde la red es el índice. Público porque Infrastructure lo usa.</summary>
    public static ProjectsDomainException ClientPurchaseOrderNumberTaken() => new(
        ProjectsErrorCodes.ValidationFailed,
        "Another purchase order in force of the project already uses that number.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Number"] = ["Ya hay una orden vigente con ese número en el proyecto."],
        });

    /// <summary>El 422 del responsable que no puede trabajar en proyectos, el mismo en las dos altas y en la edición.</summary>
    public static ProjectsDomainException ResponsibleNotEligible() => new(
        ProjectsErrorCodes.ResponsibleNotEligible,
        "The responsible member must be an active member who can work on projects.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ResponsibleMemberId"] = ["Elige a alguien que pueda trabajar en proyectos."],
        });

    /// <summary>El 422 del cliente que no existe en el tenant o está inactivo, el mismo en el handler y en la unidad de trabajo que lo
    /// comprueba bajo candado (spec 2026-12-21, 587: allí también se exige que esté activo, así que cubre al fusionado). Público porque
    /// Infrastructure lo usa. El texto es cierto en los dos sitios («no está disponible» cubre inexistente e inactivo); el código y la clave
    /// <c>CustomerId</c> son el contrato del alta en blanco. Desde cotización se traduce a <see cref="QuotationCustomerNotFound"/>.</summary>
    public static ProjectsDomainException CustomerNotFound() => new(
        ProjectsErrorCodes.CustomerNotFound,
        "The customer does not exist in this tenant or is not available.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["CustomerId"] = ["Ese cliente no está disponible; elige otro."],
        });

    /// <summary>El mismo código en el alta desde cotización (D-1 de la tarjeta 587): ese formulario no tiene campo de cliente, así que el 422
    /// marca el de la cotización, y no se invita a elegir otro porque ahí no se elige.</summary>
    public static ProjectsDomainException QuotationCustomerNotFound() => new(
        ProjectsErrorCodes.CustomerNotFound,
        "The customer of this quotation does not exist in this tenant or is not available.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["QuotationId"] = ["El cliente de esta cotización no está disponible."],
        });

    /// <summary>422 <c>company_invalid</c> en <c>billingCompanyId</c> (tarjeta 650): la empresa no existe en este espacio de trabajo o se está
    /// eligiendo una inactiva. Público porque Infrastructure lo usa cuando el borrado de la empresa gana la carrera.</summary>
    public static ProjectsDomainException BillingCompanyInvalid() => new(
        ProjectsErrorCodes.BillingCompanyInvalid,
        "The billing company does not exist in this tenant or cannot be chosen.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["BillingCompanyId"] = ["Esa empresa no está disponible; elige otra."],
        });

    /// <summary>El mismo <c>company_invalid</c>, en <c>billingAccount</c>: la cuenta no es de la empresa, no está en la moneda del proyecto o
    /// viene sin empresa.</summary>
    public static ProjectsDomainException BillingAccountInvalid() => new(
        ProjectsErrorCodes.BillingCompanyInvalid,
        "The billing account does not belong to the company or is not in the project currency.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["BillingAccount"] = ["Elige una cuenta de la empresa en la moneda del proyecto."],
        });

    public static ProjectsDomainException ChargeModeInvalid() => new(
        ProjectsErrorCodes.ChargeModeInvalid, "Only a project billed by what was executed can do this.");

    public static ProjectsDomainException ChargeCompanyRequired() => new(
        ProjectsErrorCodes.ChargeCompanyRequired,
        "The project needs a billing company.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["BillingCompanyId"] = ["Elige la empresa que factura."],
        });
}
