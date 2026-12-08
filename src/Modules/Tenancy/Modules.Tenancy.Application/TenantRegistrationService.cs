using BuildingBlocks.Application;
using Modules.Audit.Application;
using Modules.Identity.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

public sealed class TenantRegistrationService(
    ITenantRepository tenantRepository,
    IMembershipRepository membershipRepository,
    ITenantModuleRepository tenantModuleRepository,
    ITenantModuleDefaults tenantModuleDefaults,
    ITenancyUnitOfWork unitOfWork,
    IAuditRecorder auditRecorder,
    IOutboxWriter outboxWriter,
    IClock clock,
    ITenantSlugAvailability slugAvailability,
    ITenantSlugSuggestions slugSuggestions,
    IEnumerable<INewTenantProvisioning> provisioning,
    ITenantSlugDirectory slugDirectory,
    ITenantWorkspaceCreation workspaceCreation,
    ITenantAccessVersion tenantAccessVersion,
    INewTenantProvisioningLog provisioningLog,
    IUserDirectory userDirectory)
    : ITenantRegistration
{
    /// <summary>D-6 del spec 2026-12-02: cuántos workspaces crea una persona en <see cref="WorkspaceLimitWindow"/>.</summary>
    private const int DailyWorkspaceLimit = 5;
    private static readonly TimeSpan WorkspaceLimitWindow = TimeSpan.FromHours(24);

    /// <summary>Hasta cuándo el mismo pedido repetido devuelve el workspace que ya creó, en vez de <c>slug.taken</c>.</summary>
    private static readonly TimeSpan WorkspaceRetryWindow = TimeSpan.FromMinutes(10);

    /// <summary>Cuántas veces se guarda un alta con slug generado antes de dejar salir <c>tenancy.slug.taken</c>.</summary>
    private const int GeneratedSlugAttempts = 3;
    private const string SlugTakenCode = "tenancy.slug.taken";

    private static readonly string[] AdminRoles = [Membership.AdminRole];
    private const string Origin = Membership.RegistrationOrigin;

    public async Task EnsureRegistrableAsync(TenantRegistrationData data, CancellationToken cancellationToken)
    {
        // Mismas reglas y códigos que Tenant.Create: el formato falla antes de tocar la base.
        string? slug = null;
        if (data.GeneratesSlug)
        {
            Tenant.EnsureValidRegistrationSettings(
                data.DisplayName, data.DefaultCulture, data.TimeZone, data.DateFormat, data.Country, data.Language);
        }
        else
        {
            slug = Tenant.EnsureValidRegistration(
                data.Slug, data.DisplayName, data.DefaultCulture, data.TimeZone, data.DateFormat, data.Country, data.Language);
        }

        Membership.EnsureValidOwnerDisplayName(data.OwnerName);

        if (slug is not null && await slugAvailability.IsTakenAsync(slug, cancellationToken))
        {
            throw new TenantDomainException(SlugTakenCode, "Tenant slug is already in use.");
        }
    }

    public async Task<Guid> RegisterOwnerTenantAsync(
        Guid ownerUserId,
        TenantRegistrationData data,
        string correlationId,
        CancellationToken cancellationToken)
    {
        // Con slug escrito el índice único frena el doble envío. Con slug generado cada envío recibiría otro, así que, como en
        // el workspace, el candado de la persona serializa los envíos y la repetición se reconoce por el nombre.
        await using var scope = data.GeneratesSlug
            ? await BeginOwnerScopeAsync(ownerUserId, cancellationToken)
            : null;
        var now = clock.UtcNow;
        if (data.GeneratesSlug
            && await FindRecentOwnedAsync(ownerUserId, data.DisplayName, now, cancellationToken) is { } repeated)
        {
            return repeated.Value;
        }

        var tenantId = TenantId.New();

        // Spec 2026-10-07, «Alta por signup»: los módulos del tenant se commitean con el tenant y la
        // membresía, así que un tenant nunca existe sin las filas que le tocan. Cuáles, lo decide
        // Entitlements:GrantDefaultModulesOnSignup.
        await SaveWithSlugAsync(
            data,
            async candidate =>
            {
                AddOwnedTenant(
                    tenantId, ownerUserId, candidate, tenantModuleDefaults.ForNewTenants, [], TenantModuleSources.Signup,
                    candidate.OwnerName, correlationId, now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            },
            cancellationToken);
        if (scope is not null)
        {
            await scope.CommitAsync(cancellationToken);
        }

        await ProvisionAsync(tenantId, cancellationToken);
        return tenantId.Value;
    }

    private async Task<IUserLifecycleScope> BeginOwnerScopeAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var email = await userDirectory.GetEmailAsync(ownerUserId, cancellationToken)
            ?? throw new InvalidOperationException($"The owner {ownerUserId} is not an Identity user.");
        return await unitOfWork.BeginUserLifecycleScopeAsync(email, cancellationToken);
    }

    /// <summary>El tenant que la persona creó con ese nombre dentro de la ventana de repetición.</summary>
    private Task<TenantId?> FindRecentOwnedAsync(
        Guid userId, string displayName, DateTimeOffset now, CancellationToken cancellationToken) =>
        workspaceCreation.FindRecentOwnedByNameAsync(
            userId, displayName.Trim(), now - WorkspaceRetryWindow, cancellationToken);

    public async Task<bool> RegisterInvitedTenantAsync(
        TenantId tenantId,
        Guid ownerUserId,
        TenantRegistrationData data,
        IReadOnlyList<TenantModuleKey> modules,
        IReadOnlyCollection<TenantModuleKey> hiddenInMenu,
        string correlationId,
        CancellationToken cancellationToken)
    {
        EnsureClosedModuleSet(modules);
        EnsureHiddenModulesAreGranted(modules, hiddenInMenu);

        // El candado del tenant reservado serializa dos aceptaciones simultáneas (doble clic, dos pestañas): la segunda
        // espera, ve el tenant de la primera y termina sin escribir.
        await using var scope = await unitOfWork.BeginTenantChangeScopeAsync(tenantId, cancellationToken);

        var existing = await tenantRepository.GetAsync(tenantId, cancellationToken);
        if (existing is not null)
        {
            var membership = await membershipRepository.FindByUserAndTenantAsync(ownerUserId, tenantId, cancellationToken);
            if (membership is not null && existing.IsOwner(membership.Id))
            {
                return false;
            }

            // Nunca debería pasar: el id se reserva por invitación y la invitación está atada a un correo. Si pasa, no se
            // le entrega a nadie un tenant ajeno.
            throw new InvalidOperationException($"The reserved tenant {tenantId} already exists with another owner.");
        }

        AddOwnedTenant(
            tenantId, ownerUserId, data, modules, hiddenInMenu, TenantModuleSources.Invitation, data.OwnerName,
            correlationId, clock.UtcNow);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        await ProvisionAsync(tenantId, cancellationToken);
        return true;
    }

    public async Task<Guid> RegisterMemberWorkspaceAsync(
        TenantId originTenantId,
        Guid userId,
        string userEmail,
        TenantRegistrationData data,
        string correlationId,
        CancellationToken cancellationToken)
    {
        // El candado de la persona serializa el doble clic y las dos pestañas, hace exacto el tope de 24 horas y evita que
        // OrphanUserCleanupWorker borre al usuario antes del INSERT: no hay FK entre esquemas.
        await using var scope = await unitOfWork.BeginUserLifecycleScopeAsync(userEmail, cancellationToken);

        // La resolución de permisos pudo dejar la membresía en el seguimiento de este mismo scope, y EF devolvería esa
        // instancia vieja en vez de la fila.
        unitOfWork.DiscardPendingChanges();
        var origin = await EnsureCanCreateWorkspaceAsync(originTenantId, userId, cancellationToken);

        var now = clock.UtcNow;
        if (await FindRepeatedRequestAsync(userId, data, now, cancellationToken) is { } repeated)
        {
            return repeated.Value;
        }

        await EnsureWithinDailyLimitAsync(userId, now, cancellationToken);

        // El owner del workspace nuevo es la misma persona: su nombre es el del origen.
        var ownerName = origin.DisplayName;
        var tenantId = TenantId.New();
        // El reintento corre dentro de la transacción del candado: EF Core abre un savepoint en cada guardado y vuelve a él
        // si falla, así que la transacción sigue sirviendo.
        await SaveWithSlugAsync(
            data,
            async candidate =>
            {
                AddOwnedTenant(
                    tenantId, userId, candidate, tenantModuleDefaults.ForNewTenants, [], TenantModuleSources.Signup, ownerName,
                    correlationId, now);
                // Además de la del tenant nuevo: ésta queda en el de origen y une origen, nuevo y actor (§ 7).
                auditRecorder.Record(
                    originTenantId.Value,
                    userId,
                    "tenancy.workspace.created",
                    "tenant",
                    tenantId.ToString(),
                    "success",
                    [],
                    now);

                await tenantAccessVersion.BumpAsync(tenantId.Value, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            },
            cancellationToken);
        await scope.CommitAsync(cancellationToken);

        // Desde acá el workspace existe: nada lo deshace, y cerrar la pestaña no lo deja a medias.
        await tenantAccessVersion.BumpAsync(tenantId.Value, CancellationToken.None);
        await ProvisionWithoutFailingAsync(tenantId);
        return tenantId.Value;
    }

    /// <summary>§ 6.1, paso 4: todo desde la base, sin fiarse de la caché de permisos ni de lo que diga la SPA.</summary>
    /// <returns>La membresía de la persona en el tenant de origen.</returns>
    private async Task<Membership> EnsureCanCreateWorkspaceAsync(
        TenantId originTenantId, Guid userId, CancellationToken cancellationToken)
    {
        var origin = await workspaceCreation.FindAsync(originTenantId, cancellationToken);
        var membership = await membershipRepository.FindByUserAndTenantAsync(userId, originTenantId, cancellationToken);
        // Un tenant ajeno, uno inactivo y uno que no existe responden lo mismo: 403, nunca 404.
        if (origin is not { Status: TenantStatus.Active } || membership is not { State: MembershipState.Active })
        {
            throw new RequestForbiddenException(
                "authorization.denied",
                "The subject is not an active member of an active tenant.");
        }

        if (!origin.Allowed)
        {
            throw new RequestForbiddenException(
                "tenancy.workspace_creation.disabled",
                "This tenant does not let its members create workspaces.");
        }

        return membership;
    }

    /// <summary>
    /// § 6.1, paso 6: el workspace que este mismo pedido ya creó. Con slug, el que lo tiene (si no es esta misma petición, está
    /// tomado). Sin slug (spec 2026-12-08), el que la persona creó con ese nombre dentro de la ventana: el slug sugerido en la
    /// repetición ya sería otro. Valida el formato antes de buscar.
    /// </summary>
    private async Task<TenantId?> FindRepeatedRequestAsync(
        Guid userId, TenantRegistrationData data, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (data.GeneratesSlug)
        {
            Tenant.EnsureValidRegistrationSettings(
                data.DisplayName, data.DefaultCulture, data.TimeZone, data.DateFormat, data.Country, data.Language);
            return await FindRecentOwnedAsync(userId, data.DisplayName, now, cancellationToken);
        }

        var slug = Tenant.EnsureValidRegistration(
            data.Slug, data.DisplayName, data.DefaultCulture, data.TimeZone, data.DateFormat, data.Country, data.Language);
        if (await slugDirectory.FindIdBySlugAsync(slug, cancellationToken) is not { } takenBy)
        {
            return null;
        }

        return await IsSameRequestAsync(takenBy, userId, data.DisplayName, now, cancellationToken)
            ? takenBy
            : throw new TenantDomainException(SlugTakenCode, "Tenant slug is already in use.");
    }

    /// <summary>
    /// § 6.1, paso 6: el tenant que ya tiene el slug es el que esta misma persona acaba de crear con los mismos datos. Sólo
    /// confirma un tenant propio, así que no revela nada.
    /// </summary>
    private async Task<bool> IsSameRequestAsync(
        TenantId existingId, Guid userId, string displayName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await tenantRepository.GetAsync(existingId, cancellationToken);
        if (existing is not { Status: TenantStatus.Active }
            || now - existing.CreatedAt > WorkspaceRetryWindow
            || !string.Equals(existing.DisplayName, displayName.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        var membership = await membershipRepository.FindByUserAndTenantAsync(userId, existingId, cancellationToken);
        return membership is not null && existing.IsOwner(membership.Id);
    }

    /// <summary>D-6. El registro público no tiene cupo, así que puede haber más creaciones que el tope: hay sitio cuando sale de
    /// la ventana la <see cref="DailyWorkspaceLimit"/>-ésima más reciente.</summary>
    private async Task EnsureWithinDailyLimitAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var creations = await workspaceCreation.ListOwnedCreationsSinceAsync(
            userId, now - WorkspaceLimitWindow, cancellationToken);
        if (creations.Count >= DailyWorkspaceLimit)
        {
            throw new RequestRateLimitedException(
                "tenancy.workspace_creation.limit_reached",
                $"A person can create up to {DailyWorkspaceLimit} workspaces every 24 hours.",
                creations[DailyWorkspaceLimit - 1] + WorkspaceLimitWindow - now);
        }
    }

    /// <summary>
    /// Corre <paramref name="addAndSave"/> con el slug que vino. Si no vino, pide una sugerencia en cada intento: es libre al
    /// leerla pero no una reserva, y si otro alta la toma antes del guardado se descarta todo lo pendiente y se pide otra. Un
    /// slug que escribió la persona nunca se reemplaza.
    /// </summary>
    private async Task SaveWithSlugAsync(
        TenantRegistrationData data,
        Func<TenantRegistrationData, Task> addAndSave,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var candidate = data.GeneratesSlug
                ? data with { Slug = await slugSuggestions.SuggestAsync(data.DisplayName, cancellationToken) }
                : data;
            try
            {
                await addAndSave(candidate);
                return;
            }
            catch (TenantDomainException exception)
                when (exception.Code == SlugTakenCode && data.GeneratesSlug && attempt < GeneratedSlugAttempts)
            {
                unitOfWork.DiscardPendingChanges();
            }
        }
    }

    /// <summary>El tenant, sus módulos, la membresía dueña, la auditoría y el outbox, sin guardar: lo común a las tres
    /// altas.</summary>
    private void AddOwnedTenant(
        TenantId tenantId,
        Guid ownerUserId,
        TenantRegistrationData data,
        IReadOnlyCollection<TenantModuleKey> modules,
        IReadOnlyCollection<TenantModuleKey> hiddenInMenu,
        string moduleSource,
        string? ownerDisplayName,
        string correlationId,
        DateTimeOffset now)
    {
        // Los dos ids se acuñan antes que cualquiera de los dos objetos: ninguno de los dos necesita que el otro exista, sólo
        // su id. Eso es lo que deja que el tenant nazca ya nombrando a su autoridad, en vez de existir un rato sin owner.
        var membershipId = MembershipId.New();
        tenantRepository.Add(Tenant.Create(
            tenantId,
            data.Slug,
            data.DisplayName,
            data.DefaultCulture,
            data.TimeZone,
            data.DateFormat,
            membershipId,
            now,
            data.Country,
            data.Language));

        foreach (var key in modules)
        {
            var row = TenantModule.Create(tenantId, key, moduleSource, now, note: null);
            if (hiddenInMenu.Contains(key))
            {
                // La fila nace activa, así que la regla «esconder exige activa» se cumple.
                row.ChangeMenuVisibility(true);
            }

            tenantModuleRepository.Add(row);
        }

        var owner = Membership.CreateActive(
            membershipId, ownerUserId, tenantId, AdminRoles, Origin, now, ownerDisplayName);
        membershipRepository.Add(owner);

        auditRecorder.Record(
            tenantId.Value,
            ownerUserId,
            "tenancy.tenant.registered",
            "tenant",
            tenantId.ToString(),
            "success",
            [],
            now);

        foreach (var domainEvent in owner.PullDomainEvents())
        {
            outboxWriter.Add(domainEvent, correlationId);
        }
    }

    /// <summary>
    /// § 6.4: un 500 acá invitaría a reintentar un workspace que ya existe. Cada paso falla solo, queda en el log con el id del
    /// tenant y no corta los que siguen.
    /// </summary>
    private async Task ProvisionWithoutFailingAsync(TenantId tenantId)
    {
        foreach (var step in provisioning)
        {
            try
            {
                await step.ProvisionAsync(tenantId, CancellationToken.None);
            }
#pragma warning disable CA1031 // Cualquier fallo: el tenant ya está confirmado y no hay a quién devolvérselo.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                provisioningLog.Failed(tenantId, step.GetType().Name, exception);
            }
        }
    }

    /// <summary>En orden de registro y uno por vez: lo que uno deje subir corta los que siguen.</summary>
    private async Task ProvisionAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        foreach (var step in provisioning)
        {
            await step.ProvisionAsync(tenantId, cancellationToken);
        }
    }

    /// <summary>
    /// Spec 2026-12-06: lo que se esconde lo pide otro módulo, así que tampoco se confía en ello. Una clave que no se concede o
    /// que no admite esconderse es un error de programación de quien llama (500), no del usuario; falla antes del candado.
    /// </summary>
    private static void EnsureHiddenModulesAreGranted(
        IReadOnlyList<TenantModuleKey> modules, IReadOnlyCollection<TenantModuleKey> hiddenInMenu)
    {
        ArgumentNullException.ThrowIfNull(hiddenInMenu);
        foreach (var key in hiddenInMenu)
        {
            if (!modules.Contains(key))
            {
                throw new ArgumentException(
                    $"The module '{key.Value}' cannot be hidden from the menu because the tenant is not granted it.",
                    nameof(hiddenInMenu));
            }

            if (!TenantModule.SupportsMenuHiding(key))
            {
                throw new ArgumentException(
                    $"The module '{key.Value}' cannot be hidden from the menu.", nameof(hiddenInMenu));
            }
        }
    }

    /// <summary>
    /// Ruling W11 (a): la lista la arma otro módulo, así que no se confía en ella. Una clave repetida sería una violación de
    /// PK (500) y una sin sus dependencias dejaría un tenant inconsistente; las dos fallan antes del candado.
    /// </summary>
    private static void EnsureClosedModuleSet(IReadOnlyList<TenantModuleKey> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var keys = modules.ToHashSet();
        if (keys.Count != modules.Count)
        {
            throw new ArgumentException("The invited tenant modules cannot repeat a key.", nameof(modules));
        }

        var missing = keys
            .SelectMany(key => TenantModuleKeys.DependenciesOf(key).Where(dependency => !keys.Contains(dependency)))
            .Distinct()
            .ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException(
                $"The invited tenant modules miss their dependencies: {string.Join(", ", missing)}.", nameof(modules));
        }
    }
}
