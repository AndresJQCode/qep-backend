using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <param name="Slug">Spec 2026-12-08: vacío o en blanco significa que el sistema lo genera del nombre.</param>
/// <param name="OwnerName">El nombre de la persona dueña, opcional: queda en su membresía.</param>
/// <param name="Country">
/// Spec 2026-11-22: el país ISO-3166-1 alpha-2 con que nace el tenant. <c>null</c> deja el default <c>CO</c> (signup). Sólo lo
/// fija el alta invitada, con el país del distribuidor guardado: ningún cuerpo de request lo trae.
/// </param>
/// <param name="Language">Spec 2026-11-22 (i18n): <c>null</c> es el por defecto (es-419).</param>
public sealed record TenantRegistrationData(
    string DisplayName,
    string Slug,
    string DefaultCulture,
    string TimeZone,
    string DateFormat,
    string? Country = null,
    string? Language = null,
    string? OwnerName = null)
{
    public bool GeneratesSlug => string.IsNullOrWhiteSpace(Slug);
}

/// <summary>
/// Crea un tenant nuevo y su membresía de owner en una sola unidad de trabajo (ADR 0017). El
/// aprovisionamiento (<see cref="INewTenantProvisioning"/>) corre después, ya confirmado. Cada alta tiene
/// su propia autorización: el signup público mira <c>Registration:PublicTenantSignupEnabled</c>, la
/// invitada la da la invitación y la de un miembro, el interruptor de su tenant.
/// </summary>
public interface ITenantRegistration
{
    /// <summary>
    /// El signup público, con Google o con contraseña. El llamador aprovisiona primero el usuario owner y
    /// hace cumplir <c>Registration:PublicTenantSignupEnabled</c>: este método no lo mira. Sin slug, repetir el pedido (misma
    /// persona y mismo nombre) en 10 minutos devuelve el tenant ya creado, sin escribir ni aprovisionar.
    /// </summary>
    /// <returns>El id del tenant creado, o el del que ya había creado el mismo pedido.</returns>
    Task<Guid> RegisterOwnerTenantAsync(
        Guid ownerUserId,
        TenantRegistrationData data,
        string correlationId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Valida el formato de los datos, el nombre del owner y que el slug esté libre, sin escribir nada. Sin slug no mira la
    /// disponibilidad: lo genera el alta. Corre antes de cualquier rama por usuario, para que un 422 por slug tomado no delate
    /// si un email existe.
    /// </summary>
    /// <exception cref="TenantDomainException">tenancy.slug.invalid, tenancy.settings.*.invalid, tenancy.slug.taken o
    /// tenancy.membership.display_name_invalid.</exception>
    Task EnsureRegistrableAsync(TenantRegistrationData data, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-17 (mayorista), D-3 y D-17: el alta del tenant de un distribuidor al aceptar la invitación, con el id que
    /// se reservó al invitar y bajo el candado de ese tenant. Idempotente: si el tenant ya existe y su owner es una membresía
    /// de <paramref name="ownerUserId"/> (un intento anterior cortado o un doble clic), no escribe nada y devuelve
    /// <c>false</c>. Los módulos son los que pide quien llama, con origen <c>invitation</c>, no los del signup. <b>No</b> mira
    /// <c>Registration:PublicTenantSignupEnabled</c>: la invitación es la autorización, y lo decide quien llama.
    /// </summary>
    /// <param name="hiddenInMenu">
    /// Spec 2026-12-06: de <paramref name="modules"/>, los que nacen escondidos del menú (<c>hidden_in_menu</c>). Lo decide
    /// quien llama (Mayorista, D-21), Tenancy lo valida (cada clave debe estar en <paramref name="modules"/> y admitir
    /// esconderse) y la fila nace así en el mismo commit que el tenant. Un reintento sobre un tenant que ya existe no lo toca.
    /// </param>
    /// <returns><c>true</c> si creó el tenant; <c>false</c> si ya existía con ese owner.</returns>
    /// <exception cref="InvalidOperationException">El tenant reservado existe con otro owner.</exception>
    Task<bool> RegisterInvitedTenantAsync(
        TenantId tenantId,
        Guid ownerUserId,
        TenantRegistrationData data,
        IReadOnlyList<TenantModuleKey> modules,
        IReadOnlyCollection<TenantModuleKey> hiddenInMenu,
        string correlationId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-12-02: un miembro activo crea un workspace desde <paramref name="originTenantId"/> y queda dueño. Bajo el candado
    /// de la persona relee de la base la membresía, el estado y el interruptor del origen; del origen sólo se copia el nombre de
    /// la persona. El mismo pedido repetido en 10 minutos devuelve el tenant ya creado sin escribir (sin slug, «el mismo pedido»
    /// es la misma persona y el mismo nombre). <b>No</b> mira
    /// <c>Registration:PublicTenantSignupEnabled</c> (D-4). Un fallo del aprovisionamiento se registra y no sube.
    /// </summary>
    /// <param name="userEmail">El correo del usuario en Identity: es la clave del candado.</param>
    /// <returns>El id del tenant creado, o el del que ya había creado el mismo pedido.</returns>
    /// <exception cref="TenantDomainException">tenancy.slug.*, tenancy.settings.*.invalid.</exception>
    Task<Guid> RegisterMemberWorkspaceAsync(
        TenantId originTenantId,
        Guid userId,
        string userEmail,
        TenantRegistrationData data,
        string correlationId,
        CancellationToken cancellationToken);
}
