using BuildingBlocks.Domain;

namespace Modules.Tenancy.Domain;

/// <summary>
/// La relación explícita entre un usuario y un tenant. Según el ADR 0016 el agregado
/// Membership pertenece a Tenancy: guarda la referencia al usuario sólo por id, su estado
/// de ciclo de vida, las referencias de rol (que resuelve Authorization) y fechas de auditoría.
/// Invitar a un usuario crea la Membership en <see cref="MembershipState.Invited"/>;
/// el primer login externo que coincida la acepta y la pasa a <see cref="MembershipState.Active"/>.
/// </summary>
public sealed class Membership
{
    /// <summary>Ventana de invitación por defecto, según el ADR 0016 (72 horas).</summary>
    public static readonly TimeSpan DefaultInvitationTimeToLive = TimeSpan.FromHours(72);

    /// <summary>
    /// Origen de la membresía que nace con el auto-registro del tenant (ADR 0017). Es historia,
    /// no autoridad: quién manda en el tenant lo dice <see cref="Tenant.OwnerMembershipId"/>.
    /// </summary>
    public const string RegistrationOrigin = "registration";

    /// <summary>
    /// Referencia al rol de sistema `admin` del catálogo de Authorization
    /// (<c>SystemRoleKeys.Admin</c>). Tenancy guarda roles sólo como referencias y no puede
    /// importar ese assembly, así que la clave se repite acá por su nombre.
    /// </summary>
    public const string AdminRole = "admin";

    /// <summary>
    /// Largo máximo del nombre de la persona. Es el mismo de la columna <c>display_name</c> y del
    /// validador de Application: las tres capas tienen que decir lo mismo.
    /// </summary>
    public const int DisplayNameMaxLength = 150;

    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly List<string> _roles = [];

    private Membership()
    {
    }

    private Membership(
        MembershipId id,
        Guid userId,
        TenantId tenantId,
        IEnumerable<string> roles,
        string origin,
        DateTimeOffset invitedAt,
        DateTimeOffset expiresAt)
    {
        Id = id;
        UserId = userId;
        TenantId = tenantId;
        _roles.AddRange(NormalizeRoles(roles));
        Origin = ValidateOrigin(origin);
        State = MembershipState.Invited;
        InvitedAt = invitedAt;
        ExpiresAt = expiresAt;
        Version = 1;
        CreatedAt = invitedAt;
        UpdatedAt = invitedAt;
    }

    public MembershipId Id { get; private set; }

    public Guid UserId { get; private set; }

    public TenantId TenantId { get; private set; }

    public MembershipState State { get; private set; }

    public string Origin { get; private set; } = string.Empty;

    /// <summary>
    /// El nombre con el que el tenant presenta a esta persona; hoy lo imprime el PDF de
    /// cotización en la ficha "Asesor". Vive en la membresía y no en el usuario de Identity
    /// porque el usuario es global: con el nombre ahí, el admin de otro tenant cambiaría lo que
    /// imprimen los PDFs de este. Nulo en las filas anteriores a este cambio y en el owner de
    /// registro, que nunca pasó por una invitación; se carga desde el roster con
    /// <see cref="UpdateProfile"/>.
    /// </summary>
    public string? DisplayName { get; private set; }

    /// <summary>
    /// El código con el que un sistema externo del tenant (ERP, contabilidad) identifica a esta
    /// persona, para que sus registros y los de QEP casen (spec 2026-09-24). Opcional (D1): nulo
    /// significa "no tiene código allá". Entero positivo (D2), así que <c>0012</c> y <c>12</c> son
    /// el mismo. La unicidad por tenant (D3) no vive acá —una membresía no ve a las demás—: la
    /// sostiene el índice único parcial de la base, con un chequeo previo en los handlers para
    /// responder claro. Una membresía quitada lo conserva y lo sigue bloqueando (D4) mientras la
    /// fila exista: si su usuario se borra por no tener historia, la fila se purga y el código
    /// queda libre (spec 2026-10-02, <see cref="EnsurePurgeable"/>).
    /// </summary>
    public int? AdvisorCode { get; private set; }

    /// <summary>
    /// Optional work mobile in E.164, per membership (the same person can use a different number in
    /// each company). Only the number the member or an admin typed; the HR fallback is resolved on
    /// read and never copied here.
    /// </summary>
    public string? PhoneE164 { get; private set; }

    public DateTimeOffset InvitedAt { get; private set; }

    public DateTimeOffset? AcceptedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>
    /// SHA-256 (hex minúsculo) del token de invitación que viaja en el email. Sólo el hash
    /// se persiste: el valor plano existe únicamente dentro del evento
    /// <see cref="MembershipInvitedDomainEvent"/>, rumbo al outbox y al email — quien lea
    /// la tabla no puede armar un link válido. Es nulo para la membresía del owner (nunca
    /// fue invitada) y para las filas anteriores a este cambio.
    /// </summary>
    public string? InvitationTokenHash { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// ¿La membresía todavía le da o le promete acceso a la persona?
    /// <see cref="MembershipState.Invited"/> lo promete, <see cref="MembershipState.Active"/> lo da
    /// y <see cref="MembershipState.Suspended"/> lo puede volver a dar con <see cref="Reactivate"/>.
    /// </summary>
    /// <remarks>
    /// Es la única frontera entre las membresías que retienen al usuario ante el borrado de
    /// huérfanos (<c>MembershipUserReferenceProbe</c>) y las que se pueden purgar con él
    /// (<see cref="EnsurePurgeable"/>, spec 2026-10-02). Escrita una sola vez para que un estado
    /// nuevo no quede clasificado distinto en cada lado: si la sonda lo soltara y la purga lo
    /// rechazara, el worker fallaría con el mismo mensaje en cada tick, para siempre.
    /// </remarks>
    public bool GrantsOrPromisesAccess =>
        State is MembershipState.Invited or MembershipState.Active or MembershipState.Suspended;

    public IReadOnlyCollection<string> Roles => _roles.AsReadOnly();

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    /// <summary>
    /// Crea una membresía invitada que vence en <paramref name="invitedAt"/> más
    /// <paramref name="timeToLive"/> (72 horas por defecto, según el ADR 0016).
    /// </summary>
    public static Membership Invite(
        MembershipId id,
        Guid userId,
        TenantId tenantId,
        string displayName,
        IEnumerable<string> roles,
        string origin,
        string invitationToken,
        string invitationTokenHash,
        DateTimeOffset invitedAt,
        TimeSpan timeToLive,
        int? advisorCode = null)
    {
        if (userId == Guid.Empty)
        {
            throw new TenantDomainException(
                "tenancy.membership.user_required",
                "A membership requires a user reference.");
        }

        if (timeToLive <= TimeSpan.Zero)
        {
            throw new TenantDomainException(
                "tenancy.membership.ttl_invalid",
                "Invitation time-to-live must be positive.");
        }

        ValidateInvitationToken(invitationToken, invitationTokenHash);
        var normalizedName = NormalizeDisplayName(displayName);
        var normalizedCode = NormalizeAdvisorCode(advisorCode);

        var membership = new Membership(
            id,
            userId,
            tenantId,
            roles,
            origin,
            invitedAt,
            invitedAt + timeToLive)
        {
            InvitationTokenHash = invitationTokenHash,
            DisplayName = normalizedName,
            AdvisorCode = normalizedCode,
        };
        membership._domainEvents.Add(new MembershipInvitedDomainEvent(
            Guid.CreateVersion7(),
            invitedAt,
            membership.Id,
            membership.TenantId,
            membership.UserId,
            membership.ExpiresAt,
            invitationToken));
        return membership;
    }

    /// <summary>
    /// Crea una membresía que ya está en <see cref="MembershipState.Active"/>. Sirve para
    /// dar de alta al owner de un tenant auto-registrado (ADR 0017), la única
    /// excepción al ciclo de invitar-y-luego-aceptar.
    /// </summary>
    public static Membership CreateActive(
        MembershipId id,
        Guid userId,
        TenantId tenantId,
        IEnumerable<string> roles,
        string origin,
        DateTimeOffset createdAt,
        string? displayName = null)
    {
        if (userId == Guid.Empty)
        {
            throw new TenantDomainException(
                "tenancy.membership.user_required",
                "A membership requires a user reference.");
        }

        var membership = new Membership(
            id,
            userId,
            tenantId,
            roles,
            origin,
            createdAt,
            createdAt)
        {
            State = MembershipState.Active,
            AcceptedAt = createdAt,
            DisplayName = EnsureValidOwnerDisplayName(displayName),
        };
        membership._domainEvents.Add(new MembershipAcceptedDomainEvent(
            Guid.CreateVersion7(),
            createdAt,
            membership.Id,
            membership.TenantId,
            membership.UserId));
        return membership;
    }

    /// <summary>
    /// El nombre opcional del owner de un alta: vacío o en blanco es <c>null</c>; si trae texto, rigen las reglas del nombre
    /// (recortado, máximo <see cref="DisplayNameMaxLength"/>). Es estático para validar el alta antes de aprovisionar al usuario.
    /// </summary>
    /// <exception cref="TenantDomainException">tenancy.membership.display_name_invalid.</exception>
    public static string? EnsureValidOwnerDisplayName(string? displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? null : NormalizeDisplayName(displayName);

    /// <summary>
    /// Acepta una membresía invitada y la pasa a
    /// <see cref="MembershipState.Active"/>. Es idempotente para una membresía que ya
    /// está activa. Rechaza aceptar una invitación vencida (y la pasa a
    /// <see cref="MembershipState.Expired"/>) o un estado que no sea invitado ni activo.
    /// </summary>
    public void Accept(DateTimeOffset occurredAt)
    {
        if (State == MembershipState.Active)
        {
            return;
        }

        if (State != MembershipState.Invited)
        {
            throw new TenantDomainException(
                "tenancy.membership.not_invited",
                "Only an invited membership can be accepted.");
        }

        if (occurredAt > ExpiresAt)
        {
            Expire(occurredAt);
            throw new TenantDomainException(
                "tenancy.membership.invitation_expired",
                "The invitation has expired.");
        }

        State = MembershipState.Active;
        AcceptedAt = occurredAt;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new MembershipAcceptedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            TenantId,
            UserId));
    }

    /// <summary>
    /// Vence una membresía invitada cuya ventana de invitación ya pasó. No hace nada en
    /// cualquier otro estado ni antes del vencimiento.
    /// </summary>
    public bool Expire(DateTimeOffset occurredAt)
    {
        if (State != MembershipState.Invited || occurredAt <= ExpiresAt)
        {
            return false;
        }

        State = MembershipState.Expired;
        Version++;
        UpdatedAt = occurredAt;
        return true;
    }

    /// <summary>
    /// Renueva en el lugar una invitación vencida o una membresía quitada, con ventana nueva y los
    /// roles que se den ahora.
    /// </summary>
    /// <remarks>
    /// En el lugar, y no creando una segunda membresía: (UserId, TenantId) es un índice
    /// UNIQUE, así que un usuario tiene exactamente una membresía por tenant. Ver SDD-CT-15.
    ///
    /// Existe porque el vencimiento es perezoso: sólo <see cref="Accept"/> pasa una invitación
    /// a <see cref="MembershipState.Expired"/>, y eso ocurre únicamente cuando la persona
    /// intenta entrar. Quien nunca lo intenta queda en <see cref="MembershipState.Invited"/>
    /// con un ExpiresAt en el pasado para siempre, y volver a invitarla devolvía esa fila
    /// muerta sin tocar: ni invitación nueva, ni error, ni aviso. Ver SDD-OD-04.
    ///
    /// Una membresía quitada también se renueva: el owner decidió que a una persona quitada se la
    /// puede volver a invitar. Vuelve a <see cref="MembershipState.Invited"/> y no a
    /// <see cref="MembershipState.Active"/>, así que tiene que aceptar de nuevo: nadie recupera el
    /// acceso sólo porque alguien lo invitó. Una suspendida, en cambio, se rechaza: se levanta con
    /// <see cref="Reactivate"/>, que es una operación separada (SDD-OD-13).
    ///
    /// Una invitación todavía válida se rechaza en vez de renovarse: extender una ventana viva
    /// invalida en silencio el link que ya está en la bandeja de alguien.
    ///
    /// El nombre se reescribe junto con los roles: quien renueva una invitación la está armando
    /// de nuevo (spec 2026-09-11, D5).
    ///
    /// El código de asesor no viaja igual que el nombre: uno en el cuerpo reemplaza al que había,
    /// pero un cuerpo sin código lo conserva (spec 2026-09-24, Application y API). Así una quitada
    /// que vuelve no pierde ni libera su código (D4); borrarlo es sólo por
    /// <see cref="UpdateProfile"/>. La unicidad la revisa el handler antes de llamar acá. Una
    /// quitada que ya se purgó con su usuario (spec 2026-10-02) no llega acá: no hay fila que
    /// renovar.
    /// </remarks>
    public void Reinvite(
        string displayName,
        IEnumerable<string> roles,
        string invitationToken,
        string invitationTokenHash,
        DateTimeOffset occurredAt,
        TimeSpan timeToLive,
        int? advisorCode = null)
    {
        if (timeToLive <= TimeSpan.Zero)
        {
            throw new TenantDomainException(
                "tenancy.membership.ttl_invalid",
                "Invitation time-to-live must be positive.");
        }

        ValidateInvitationToken(invitationToken, invitationTokenHash);
        var normalizedName = NormalizeDisplayName(displayName);
        var normalizedCode = NormalizeAdvisorCode(advisorCode);

        if (State == MembershipState.Invited && occurredAt <= ExpiresAt)
        {
            throw new TenantDomainException(
                "tenancy.membership.invitation_still_valid",
                "The invitation has not expired yet.");
        }

        if (State is not (MembershipState.Invited or MembershipState.Expired or MembershipState.Removed))
        {
            throw new TenantDomainException(
                "tenancy.membership.not_reinvitable",
                "Only a lapsed, expired or removed membership can be re-invited.");
        }

        _roles.Clear();
        _roles.AddRange(NormalizeRoles(roles));
        DisplayName = normalizedName;
        // Nulo es "sin cambios", no "borrar": ver el <remarks>.
        AdvisorCode = normalizedCode ?? AdvisorCode;
        State = MembershipState.Invited;
        InvitedAt = occurredAt;
        ExpiresAt = occurredAt + timeToLive;
        AcceptedAt = null;
        // Rotar el token invalida el link anterior que quedó en alguna bandeja; el vigente
        // viaja en el evento re-emitido, que es lo que dispara el email nuevo.
        InvitationTokenHash = invitationTokenHash;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new MembershipInvitedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            TenantId,
            UserId,
            ExpiresAt,
            invitationToken));
    }

    /// <summary>
    /// Suspende una membresía activa, bloqueando el acceso sin descartarla.
    /// Sólo es válido desde <see cref="MembershipState.Active"/>. Se vuelve con
    /// <see cref="Reactivate"/> y no re-invitando: <see cref="Reinvite"/> rechaza una membresía
    /// suspendida (SDD-OD-13).
    /// </summary>
    public void Suspend(Tenant tenant, DateTimeOffset occurredAt)
    {
        EnsureNotOwner(tenant, "The tenant owner membership cannot be suspended.");

        if (State != MembershipState.Active)
        {
            throw new TenantDomainException(
                "tenancy.membership.not_active",
                "Only an active membership can be suspended.");
        }

        State = MembershipState.Suspended;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new MembershipSuspendedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            TenantId,
            UserId));
    }

    /// <summary>
    /// Devuelve una membresía suspendida a <see cref="MembershipState.Active"/>.
    /// </summary>
    /// <remarks>
    /// Sólo desde <see cref="MembershipState.Suspended"/>. No desde `Expired`, que es una
    /// invitación vencida y le corresponde a `Reinvite`: mezclarlos borraría la diferencia
    /// entre "se le venció el plazo" y "alguien decidió suspenderla".
    ///
    /// `AcceptedAt` se conserva intacto. La persona ya aceptó su invitación una vez, y
    /// pedirle que acepte de nuevo sería pedirle que confirme lo que ya confirmó.
    ///
    /// Lo agregó AUTH-11. Hasta entonces una suspensión era un callejón sin salida — `Reinvite`
    /// rechaza una membresía suspendida y nada más podía moverla — así que alguien suspendido
    /// por error no tenía forma de volver desde el producto. El owner eligió una operación
    /// separada en vez de que re-invitar restaure, porque son dos intenciones distintas: si
    /// invitar también restaurara, un administrador podría deshacer la suspensión que puso
    /// otro sin llegar a darse cuenta. Ver SDD-OD-13.
    /// </remarks>
    public void Reactivate(DateTimeOffset occurredAt)
    {
        if (State != MembershipState.Suspended)
        {
            throw new TenantDomainException(
                "tenancy.membership.not_reactivatable",
                "Only a suspended membership can be reactivated.");
        }

        State = MembershipState.Active;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new MembershipReactivatedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            TenantId,
            UserId));
    }

    /// <summary>
    /// Quita una membresía: la persona pierde el acceso y deja de aparecer en el roster. Válido
    /// desde <see cref="MembershipState.Invited"/>, <see cref="MembershipState.Active"/> o
    /// <see cref="MembershipState.Suspended"/>. No es permanente: volver a invitar a la persona
    /// reutiliza esta fila y la devuelve a <see cref="MembershipState.Invited"/>
    /// (<see cref="Reinvite"/>), así que tiene que aceptar de nuevo. Eso vale mientras la fila
    /// exista: si la persona no tiene historia, Identity borra su usuario y esta fila se purga con
    /// él (spec 2026-10-02), y la próxima invitación crea una membresía nueva.
    /// </summary>
    public void Remove(Tenant tenant, DateTimeOffset occurredAt)
    {
        EnsureNotOwner(tenant, "The tenant owner membership cannot be removed.");

        if (State is MembershipState.Removed or MembershipState.Expired)
        {
            throw new TenantDomainException(
                "tenancy.membership.already_terminal",
                "The membership is already removed or expired.");
        }

        State = MembershipState.Removed;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new MembershipRemovedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            TenantId,
            UserId));
    }

    /// <summary>
    /// La membresía se va porque se elimina la empresa entera (spec 2026-12-08): vale para cualquier estado y también para el
    /// owner, que no queda sin autoridad que restituir. Levanta el mismo evento que <see cref="Remove"/> para que
    /// <c>OrphanUserCleanupWorker</c> y <c>SessionRevocationWorker</c> decidan sobre la cuenta como siempre.
    /// </summary>
    public void ReleaseWithTenant(DateTimeOffset occurredAt)
    {
        State = MembershipState.Removed;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new MembershipRemovedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            TenantId,
            UserId));
    }

    /// <summary>
    /// Rechaza el borrado físico de una membresía que todavía da o promete acceso. Sólo una
    /// <see cref="MembershipState.Removed"/> o una <see cref="MembershipState.Expired"/> se pueden
    /// purgar, y sólo cuando Identity está por borrar a su usuario por no tener historia (spec
    /// 2026-10-02).
    /// </summary>
    /// <remarks>
    /// La frontera es <see cref="GrantsOrPromisesAccess"/>, la misma que usa
    /// <c>MembershipUserReferenceProbe</c> para decidir que el usuario es huérfano. Se revisa acá
    /// para que el purgador no tenga que confiar en que la sonda ya la miró. No hay transición: la
    /// fila desaparece, y lo que queda de ella es la auditoría.
    /// </remarks>
    public void EnsurePurgeable()
    {
        if (GrantsOrPromisesAccess)
        {
            throw new TenantDomainException(
                "tenancy.membership.not_purgeable",
                "Only a removed or expired membership can be purged.");
        }
    }

    public void ChangeRoles(Tenant tenant, IEnumerable<string> roles, DateTimeOffset occurredAt)
    {
        if (State is MembershipState.Removed or MembershipState.Expired)
        {
            throw new TenantDomainException(
                "tenancy.membership.already_terminal",
                "Roles cannot be changed for a removed or expired membership.");
        }

        var normalizedRoles = NormalizeRoles(roles).ToArray();
        if (normalizedRoles.Length == 0)
        {
            throw new TenantDomainException(
                "tenancy.membership.roles_required",
                "A membership requires at least one role.");
        }

        // El owner es la última autoridad del tenant y nadie puede devolverle el rol si lo
        // pierde: quitárselo dejaría la administración en manos de miembros revocables.
        // Cambiar roles conservando `admin` sí está permitido.
        if (tenant.IsOwner(Id) &&
            !normalizedRoles.Contains(AdminRole, StringComparer.Ordinal))
        {
            throw new TenantDomainException(
                "tenancy.membership.owner_protected",
                "The tenant owner membership must keep the admin role.");
        }

        if (_roles.SequenceEqual(normalizedRoles, StringComparer.Ordinal))
        {
            return;
        }

        var previousRoles = _roles.ToArray();
        _roles.Clear();
        _roles.AddRange(normalizedRoles);
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new MembershipRolesChangedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            TenantId,
            UserId,
            previousRoles,
            normalizedRoles));
    }

    /// <summary>
    /// Cambia el perfil de la persona: el nombre y el código de asesor (spec 2026-09-24, D6).
    /// Vale en cualquier estado: el perfil es presentación y no cambia el acceso.
    /// </summary>
    /// <remarks>
    /// Los dos se validan antes de tocar nada, así que un rechazo no deja el nombre cambiado y el
    /// código viejo. La unicidad del código no se mira acá —una membresía no ve a las demás—: la
    /// revisa el handler y, ante una carrera, el índice de la base.
    /// </remarks>
    /// <returns>
    /// <c>false</c> —sin tocar versión ni fecha— cuando nombre y código normalizados son los que
    /// ya tiene. Un guardado repetido no invalida el If-Match de otra pestaña ni deja auditado un
    /// cambio que no ocurrió.
    /// </returns>
    public bool UpdateProfile(string displayName, int? advisorCode, DateTimeOffset occurredAt) =>
        UpdateProfile(displayName, advisorCode, PhoneChange.Keep, occurredAt).Profile;

    /// <summary>
    /// Same as the overload without a phone, plus the three-state phone. The version goes up once
    /// when anything changed, so an admin's single save never costs two version bumps.
    /// </summary>
    public MembershipProfileChanges UpdateProfile(
        string displayName,
        int? advisorCode,
        PhoneChange phone,
        DateTimeOffset occurredAt)
    {
        var normalizedName = NormalizeDisplayName(displayName);
        var normalizedCode = NormalizeAdvisorCode(advisorCode);
        // Validated before touching anything, like the name and the code.
        var normalizedPhone = phone.Provided ? MemberPhone.Normalize(phone.Value) : PhoneE164;

        var profileChanged =
            !string.Equals(DisplayName, normalizedName, StringComparison.Ordinal) ||
            AdvisorCode != normalizedCode;
        var phoneChanged = !string.Equals(PhoneE164, normalizedPhone, StringComparison.Ordinal);
        if (!profileChanged && !phoneChanged)
        {
            return default;
        }

        DisplayName = normalizedName;
        AdvisorCode = normalizedCode;
        PhoneE164 = normalizedPhone;
        Version++;
        UpdatedAt = occurredAt;
        return new MembershipProfileChanges(profileChanged, phoneChanged);
    }

    /// <summary>
    /// The member changes their own phone; <c>null</c> or blank clears it. Valid in any state, like
    /// the profile. Returns <c>false</c> without touching the version when nothing changed.
    /// </summary>
    public bool ChangeOwnPhone(string? phoneE164, DateTimeOffset occurredAt)
    {
        var normalized = MemberPhone.Normalize(phoneE164);
        if (string.Equals(PhoneE164, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        PhoneE164 = normalized;
        Version++;
        UpdatedAt = occurredAt;
        return true;
    }

    public IReadOnlyCollection<IDomainEvent> PullDomainEvents()
    {
        var events = _domainEvents.ToArray();
        _domainEvents.Clear();
        return events;
    }

    /// <summary>
    /// La membresía del owner (ADR 0017) no se suspende ni se quita, por nadie: es la última
    /// autoridad del tenant y no hay quien pueda restituirla.
    /// </summary>
    /// <remarks>
    /// Quién es el owner lo dice <see cref="Tenant.OwnerMembershipId"/>, no el
    /// <see cref="Origin"/> de esta membresía: el origen es su partida de nacimiento y no cambia
    /// nunca, la autoridad es del tenant y algún día se va a poder transferir.
    ///
    /// La guarda sigue en el agregado y el tenant entra por parámetro —no por un <c>bool</c>—
    /// para que ningún caso de uso nuevo pueda saltársela sin que el compilador lo frene, y para
    /// que no se pueda pasar la respuesta equivocada por descuido.
    /// </remarks>
    private void EnsureNotOwner(Tenant tenant, string message)
    {
        if (tenant.IsOwner(Id))
        {
            throw new TenantDomainException("tenancy.membership.owner_protected", message);
        }
    }

    private static IEnumerable<string> NormalizeRoles(IEnumerable<string> roles) =>
        roles
            .Select(role => role.Trim())
            .Where(role => role.Length > 0)
            .Distinct(StringComparer.Ordinal);

    private static void ValidateInvitationToken(string token, string tokenHash)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(tokenHash))
        {
            throw new TenantDomainException(
                "tenancy.membership.invitation_token_required",
                "An invitation requires a token and its hash.");
        }
    }

    private static string NormalizeDisplayName(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is 0 or > DisplayNameMaxLength)
        {
            throw new TenantDomainException(
                "tenancy.membership.display_name_invalid",
                $"Membership display name must be a non-empty value of at most {DisplayNameMaxLength} characters.");
        }

        return normalized;
    }

    // D2: entero >= 1. Nulo pasa: no tener código es un estado válido (D1).
    private static int? NormalizeAdvisorCode(int? value)
    {
        if (value is < 1)
        {
            throw new TenantDomainException(
                "tenancy.membership.advisor_code_invalid",
                "An advisor code must be a positive integer.");
        }

        return value;
    }

    private static string ValidateOrigin(string value)
    {
        var normalized = value.Trim();
        if (normalized.Length is 0 or > 50)
        {
            throw new TenantDomainException(
                "tenancy.membership.origin_invalid",
                "Membership origin must be a non-empty value of at most 50 characters.");
        }

        return normalized;
    }
}
