using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

public sealed class TenancyDbContext(DbContextOptions<TenancyDbContext> options)
    : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<Membership> Memberships => Set<Membership>();

    public DbSet<TenantModule> TenantModules => Set<TenantModule>();

    public DbSet<TenantProvider> TenantProviders => Set<TenantProvider>();

    public DbSet<TenantChange> TenantChanges => Set<TenantChange>();

    public DbSet<TenantPriceRounding> TenantPriceRoundings => Set<TenantPriceRounding>();

    public DbSet<TenantDeletion> TenantDeletions => Set<TenantDeletion>();

    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    internal DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    internal DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    internal DbSet<TenantSettingsChangeLogEntry> TenantSettingsChangeLog =>
        Set<TenantSettingsChangeLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureTenant(modelBuilder);
        ConfigureTenantModule(modelBuilder);
        ConfigureTenantProvider(modelBuilder);
        ConfigureTenantChange(modelBuilder);
        ConfigureTenantPriceRounding(modelBuilder);
        ConfigureMembership(modelBuilder);
        ConfigureTenantDeletion(modelBuilder);
        // audit.entries es propiedad del módulo Audit; acá se mapea como proyección de
        // escritura ExcludeFromMigrations para que las auditorías críticas commiteen atómicas en
        // la transacción de este contexto (ADR 0019).
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureOutbox(modelBuilder);
        ConfigureInbox(modelBuilder);
        ConfigureTenantSettingsChangeLog(modelBuilder);
    }

    private static void ConfigureTenant(ModelBuilder modelBuilder)
    {
        var tenant = modelBuilder.Entity<Tenant>();
        tenant.ToTable("tenants", "tenancy");
        tenant.HasKey(value => value.Id);
        tenant.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new TenantId(value))
            .ValueGeneratedNever();
        tenant.Property(value => value.Slug)
            .HasColumnName("slug")
            .HasMaxLength(Tenant.SlugMaxLength);
        tenant.HasIndex(value => value.Slug).IsUnique();
        tenant.Property(value => value.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20);
        tenant.Property(value => value.DisplayName)
            .HasColumnName("display_name")
            .HasMaxLength(120);
        tenant.Property(value => value.DefaultCulture)
            .HasColumnName("default_culture")
            .HasMaxLength(20);
        tenant.Property(value => value.TimeZone)
            .HasColumnName("time_zone")
            .HasMaxLength(100);
        tenant.Property(value => value.DateFormat)
            .HasColumnName("date_format")
            .HasMaxLength(30);
        tenant.Property(value => value.DefaultCurrency).HasColumnName("default_currency").HasMaxLength(3).IsRequired();
        tenant.Property(value => value.NumberFormat).HasColumnName("number_format").HasMaxLength(10).IsRequired();
        tenant.Property(value => value.Country).HasColumnName("country").HasMaxLength(2).IsRequired();
        tenant.Property(value => value.Language).HasColumnName("language").HasMaxLength(10).IsRequired();
        // Spec 2026-12-12: los Colores de la empresa, #RRGGBB o null (sin configurar). Sin DEFAULT: un pod viejo no las nombra.
        tenant.Property(value => value.BrandColor).HasColumnName("brand_color").HasMaxLength(7);
        tenant.Property(value => value.ActionColor).HasColumnName("action_color").HasMaxLength(7);
        // Spec 2026-12-02: apagado por defecto. El DEFAULT queda en la columna porque durante el rollout un pod viejo inserta
        // tenants sin nombrarla.
        tenant.Property(value => value.AllowMemberWorkspaceCreation)
            .HasColumnName("allow_member_workspace_creation")
            .IsRequired()
            .HasDefaultValue(false);
        tenant.Property(value => value.PersonTypeRequirement)
            .HasColumnName("person_type_requirement")
            .HasMaxLength(20)
            .HasConversion<string>()
            .IsRequired();
        // Política de datos del cliente (spec 2026-11-09): cuatro bool NOT NULL DEFAULT true, dos por
        // campo. Complejo y no owned: es un valor, y `Default`/`Always` son instancias compartidas
        // que una entidad owned no admite en dos lugares. El default de la columna rellena a los
        // tenants existentes con «todo exigido», el comportamiento de antes.
        tenant.ComplexProperty(value => value.CustomerFieldPolicy, policy =>
        {
            policy.ComplexProperty(value => value.Document, document =>
            {
                document.Property(value => value.OnCustomerSave)
                    .HasColumnName("customer_document_required_on_save")
                    .IsRequired()
                    .HasDefaultValue(true);
                document.Property(value => value.OnBilling)
                    .HasColumnName("customer_document_required_on_billing")
                    .IsRequired()
                    .HasDefaultValue(true);
            });
            policy.ComplexProperty(value => value.City, city =>
            {
                city.Property(value => value.OnCustomerSave)
                    .HasColumnName("customer_city_required_on_save")
                    .IsRequired()
                    .HasDefaultValue(true);
                city.Property(value => value.OnBilling)
                    .HasColumnName("customer_city_required_on_billing")
                    .IsRequired()
                    .HasDefaultValue(true);
            });
        });
        // 512 es el largo de storage.file_resources.public_storage_key (StorageDbContext.cs:56):
        // la clave que se guarda acá es esa misma.
        tenant.Property(value => value.LogoFileId).HasColumnName("logo_file_id");
        tenant.Property(value => value.LogoPublicKey)
            .HasColumnName("logo_public_key")
            .HasMaxLength(512);
        // Sin FK a tenancy.memberships a propósito: memberships.tenant_id ya apunta acá, así que
        // la restricción cerraría un ciclo y EF no podría ordenar los INSERT del registro (las dos
        // filas nacen en la misma transacción). La integridad la sostiene el agregado, que es el
        // único que nombra owner, y lo hace en el constructor: no hay tenant sin él.
        tenant.Property(value => value.OwnerMembershipId)
            .HasColumnName("owner_membership_id")
            .IsRequired()
            .HasConversion(
                id => id.Value,
                value => new MembershipId(value));
        tenant.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        tenant.Property(value => value.CreatedAt).HasColumnName("created_at");
        tenant.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        tenant.Ignore(value => value.DomainEvents);
    }

    // Spec 2026-10-07, «Tabla y migración». La FK va en el modelo y no sólo en SQL: sin ella EF no
    // sabe que la fila depende del tenant y puede ordenar el INSERT de tenant_modules antes que el de
    // tenants en el mismo SaveChangesAsync (23503 en TenantRegistrationService y en TenancySeeder).
    // Sin navegación en Tenant: el agregado no carga sus módulos, y no cierra ningún ciclo porque
    // tenants no apunta a tenant_modules.
    private static void ConfigureTenantModule(ModelBuilder modelBuilder)
    {
        var module = modelBuilder.Entity<TenantModule>();
        module.ToTable("tenant_modules", "tenancy", table =>
        {
            table.HasCheckConstraint(
                "CK_tenant_modules_module_key",
                "module_key IN ('catalog','customers','companies','quotations','orders','reporting','pos','messaging','pipeline','shopify','automations','suppliers','billing','developer','loans','store','ai','copilot','support','purchases','wholesale','siigo','hr','payroll','scheduling','wms','projects','coordinadora','invoicing','restaurant')");
            table.HasCheckConstraint(
                "CK_tenant_modules_source",
                "source IN ('backfill','signup','seed','manual','operator','invitation')");
            table.HasCheckConstraint("CK_tenant_modules_status", "status IN ('active','inactive')");
        });
        module.HasKey(value => new { value.TenantId, value.ModuleKey });
        module.Property(value => value.TenantId)
            .HasColumnName("tenant_id")
            .HasConversion(id => id.Value, value => new TenantId(value));
        // La única conversión de texto a clave (TenantModuleKey.Parse): una clave desconocida lanza
        // al materializar la fila, ruidoso a propósito.
        module.Property(value => value.ModuleKey)
            .HasColumnName("module_key")
            .HasMaxLength(32)
            .HasConversion(key => key.Value, value => TenantModuleKey.Parse(value));
        module.Property(value => value.EnabledAt).HasColumnName("enabled_at");
        module.Property(value => value.Source)
            .HasColumnName("source")
            .HasMaxLength(TenantModule.SourceMaxLength);
        module.Property(value => value.Note)
            .HasColumnName("note")
            .HasMaxLength(TenantModule.NoteMaxLength);
        // Spec 2026-10-08 §3: el DEFAULT se queda y se declara en el modelo. Durante el rolling update los
        // pods viejos insertan filas (signup, semilla) sin la columna, y el SQL manual del README también.
        // HasDefaultValueSql y no HasDefaultValue("active"): Status es un enum con conversión a texto
        // (decisión P3 del plan). Active vale 1, no 0, así que EF siempre manda el valor del agregado.
        module.Property(value => value.Status)
            .HasColumnName("status")
            .HasMaxLength(TenantModule.StatusMaxLength)
            .HasConversion(
                status => TenantChangeVocabulary.ToText(status),
                text => TenantChangeVocabulary.ParseModuleStatus(text))
            .HasDefaultValueSql("'active'");
        module.Property(value => value.StatusChangedAt)
            .HasColumnName("status_changed_at")
            .HasDefaultValueSql("now()");
        // Spec 2026-12-05: aditiva. HasDefaultValue(false) para que un pod viejo que inserta sin la columna no falle durante el rollout.
        module.Property(value => value.HiddenInMenu)
            .HasColumnName("hidden_in_menu")
            .HasDefaultValue(false);
        module.HasOne<Tenant>().WithMany()
            .HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    // Plan 2026-10-21: mismo molde que tenant_modules, sin source ni note (el porqué vive en tenant_changes) y
    // sin DEFAULT en status: la tabla es nueva, así que no hay pods viejos que inserten sin la columna. La FK
    // va en el modelo por la misma razón que en tenant_modules: que EF ordene los INSERT si tenant y proveedor
    // viajan en el mismo SaveChanges. La clave es texto y no un tipo: Tenancy no conoce el catálogo de Integrations, y el CHECK
    // es el que rechaza una clave desconocida.
    private static void ConfigureTenantProvider(ModelBuilder modelBuilder)
    {
        var provider = modelBuilder.Entity<TenantProvider>();
        provider.ToTable("tenant_providers", "tenancy", table =>
        {
            table.HasCheckConstraint("CK_tenant_providers_provider_key", "provider_key IN ('zenvia')");
            table.HasCheckConstraint("CK_tenant_providers_status", "status IN ('active','inactive')");
        });
        provider.HasKey(value => new { value.TenantId, value.ProviderKey });
        provider.Property(value => value.TenantId)
            .HasColumnName("tenant_id")
            .HasConversion(id => id.Value, value => new TenantId(value));
        provider.Property(value => value.ProviderKey)
            .HasColumnName("provider_key")
            .HasMaxLength(TenantProvider.ProviderKeyMaxLength);
        provider.Property(value => value.Status)
            .HasColumnName("status")
            .HasMaxLength(TenantModule.StatusMaxLength)
            .HasConversion(
                status => TenantChangeVocabulary.ToText(status),
                text => TenantChangeVocabulary.ParseModuleStatus(text));
        provider.Property(value => value.EnabledAt).HasColumnName("enabled_at");
        provider.Property(value => value.StatusChangedAt).HasColumnName("status_changed_at");
        provider.HasOne<Tenant>().WithMany()
            .HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    // Spec 2026-10-08 §3 (D12): un solo historial para módulos, proveedores (plan 2026-10-21) y estado del tenant. La FK va en el
    // modelo por la misma razón que tenant_modules: que EF ordene los INSERT del mismo SaveChanges. Sin
    // navegación en Tenant.
    private static void ConfigureTenantChange(ModelBuilder modelBuilder)
    {
        var change = modelBuilder.Entity<TenantChange>();
        change.ToTable("tenant_changes", "tenancy", table =>
        {
            table.HasCheckConstraint(
                "CK_tenant_changes_kind", "kind IN ('module','tenant_status','provider','workspaces')");
            // Plan 2026-10-21: cada clave va en su tipo de fila y sólo ahí. La forma de antes nombraba
            // tenant_status y rechazaba toda fila de proveedor.
            table.HasCheckConstraint("CK_tenant_changes_module_key", "(kind = 'module') = (module_key IS NOT NULL)");
            table.HasCheckConstraint(
                "CK_tenant_changes_provider_key",
                "(kind = 'provider') = (provider_key IS NOT NULL) AND (provider_key IS NULL OR provider_key IN ('zenvia'))");
            table.HasCheckConstraint(
                "CK_tenant_changes_reason",
                "reason IN ('contract','courtesy','nonpayment','cancellation','correction')");
        });
        change.HasKey(value => value.Id);
        change.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        change.Property(value => value.TenantId)
            .HasColumnName("tenant_id")
            .HasConversion(id => id.Value, value => new TenantId(value));
        change.Property(value => value.BatchId).HasColumnName("batch_id");
        change.Property(value => value.Kind)
            .HasColumnName("kind")
            .HasMaxLength(16)
            .HasConversion(kind => TenantChangeVocabulary.ToText(kind), text => TenantChangeVocabulary.ParseKind(text));
        // EF no le pasa null a un conversor: las filas de estado del tenant quedan con NULL.
        change.Property(value => value.ModuleKey)
            .HasColumnName("module_key")
            .HasMaxLength(32)
            .HasConversion(key => key!.Value, value => TenantModuleKey.Parse(value));
        change.Property(value => value.ProviderKey)
            .HasColumnName("provider_key")
            .HasMaxLength(TenantProvider.ProviderKeyMaxLength);
        change.Property(value => value.FromStatus).HasColumnName("from_status").HasMaxLength(TenantChange.StatusMaxLength);
        change.Property(value => value.ToStatus).HasColumnName("to_status").HasMaxLength(TenantChange.StatusMaxLength);
        change.Property(value => value.Reason)
            .HasColumnName("reason")
            .HasMaxLength(16)
            .HasConversion(reason => TenantChangeVocabulary.ToText(reason), text => TenantChangeVocabulary.ParseReason(text));
        change.Property(value => value.Note).HasColumnName("note").HasMaxLength(TenantChange.NoteMaxLength);
        change.Property(value => value.ActorUserId).HasColumnName("actor_user_id");
        change.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        change.HasIndex(value => new { value.TenantId, value.OccurredAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_tenant_changes_tenant_id_occurred_at");
        change.HasOne<Tenant>().WithMany()
            .HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    // Spec 2026-10-27: una fila por (tenant, moneda) sólo cuando la regla se aparta del valor por defecto
    // (guardar el valor por defecto la borra). La FK va en el modelo por la misma razón que tenant_modules.
    // La regla se guarda en dos columnas (decimals, mode); Rule es un valor derivado y no se mapea.
    private static void ConfigureTenantPriceRounding(ModelBuilder modelBuilder)
    {
        var rounding = modelBuilder.Entity<TenantPriceRounding>();
        rounding.ToTable("tenant_price_roundings", "tenancy");
        rounding.HasKey(value => new { value.TenantId, value.Currency });
        rounding.Property(value => value.TenantId)
            .HasColumnName("tenant_id")
            .HasConversion(id => id.Value, value => new TenantId(value));
        rounding.Property(value => value.Currency)
            .HasColumnName("currency")
            .HasMaxLength(TenantPriceRounding.CurrencyMaxLength);
        rounding.Property(value => value.Decimals)
            .HasColumnName("decimals")
            .HasConversion<short>();
        rounding.Property(value => value.Mode)
            .HasColumnName("mode")
            .HasConversion<string>()
            .HasMaxLength(TenantPriceRounding.ModeMaxLength);
        rounding.Ignore(value => value.Rule);
        rounding.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        rounding.HasOne<Tenant>().WithMany()
            .HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureMembership(ModelBuilder modelBuilder)
    {
        var membership = modelBuilder.Entity<Membership>();
        membership.ToTable("memberships", "tenancy");
        membership.HasKey(value => value.Id);
        membership.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new MembershipId(value))
            .ValueGeneratedNever();
        membership.Property(value => value.UserId).HasColumnName("user_id");
        membership.Property(value => value.TenantId)
            .HasColumnName("tenant_id")
            .HasConversion(id => id.Value, value => new TenantId(value));
        // La mitad del ciclo tenant ↔ membership que sí se declara (la otra, owner_membership_id,
        // se omite arriba). Sin ella la base aceptaba membresías con tenant_id fantasma: la regla
        // "sin FK entre agregados" aplica a user_id, que cruza a Identity, no a una referencia
        // dentro del mismo módulo. Restrict: un tenant no se borra, se suspende.
        membership.HasOne<Tenant>().WithMany()
            .HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Restrict);
        membership.Property(value => value.State)
            .HasColumnName("state")
            .HasConversion<string>()
            .HasMaxLength(20);
        membership.PrimitiveCollection<List<string>>("_roles")
            .HasColumnName("roles");
        membership.Ignore(value => value.Roles);
        membership.Property(value => value.Origin)
            .HasColumnName("origin")
            .HasMaxLength(50);
        // Nulo en las filas anteriores a este cambio y en el owner de registro, que no pasó por
        // una invitación: el nombre se carga después desde el roster. El largo sale del agregado
        // para que columna, dominio y validador no puedan divergir.
        membership.Property(value => value.DisplayName)
            .HasColumnName("display_name")
            .HasMaxLength(Membership.DisplayNameMaxLength);
        // Spec 2026-09-24. Nulo es "no tiene código en el sistema externo" (D1). Único por tenant
        // sólo cuando existe (D3): el filtro deja convivir a todas las membresías sin código. No
        // filtra por estado (D4): una quitada conserva su código y lo sigue bloqueando. El nombre
        // va explícito porque TenancyUnitOfWork lo reconoce por nombre para traducir el 23505.
        membership.Property(value => value.AdvisorCode).HasColumnName("advisor_code");
        membership.HasIndex(value => new { value.TenantId, value.AdvisorCode })
            .IsUnique()
            .HasFilter("advisor_code IS NOT NULL")
            .HasDatabaseName("IX_memberships_tenant_id_advisor_code");
        // Optional E.164 work mobile (task notices). Nullable and unindexed: nobody looks a member up
        // by phone, and two members may share a company line.
        membership.Property(value => value.PhoneE164)
            .HasColumnName("phone_e164")
            .HasMaxLength(MemberPhone.MaxLength);
        membership.Property(value => value.InvitedAt).HasColumnName("invited_at");
        membership.Property(value => value.AcceptedAt).HasColumnName("accepted_at");
        membership.Property(value => value.ExpiresAt).HasColumnName("expires_at");
        // SHA-256 en hex son 64 caracteres exactos. Nullable: el owner de registro y las
        // filas anteriores al token no tienen hash, y Postgres trata los NULL del índice
        // único como distintos entre sí.
        membership.Property(value => value.InvitationTokenHash)
            .HasColumnName("invitation_token_hash")
            .HasMaxLength(64);
        membership.HasIndex(value => value.InvitationTokenHash).IsUnique();
        membership.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        membership.Property(value => value.CreatedAt).HasColumnName("created_at");
        membership.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        membership.HasIndex(value => new { value.UserId, value.TenantId }).IsUnique();
        membership.Ignore(value => value.DomainEvents);
    }

    // Spec 2026-12-08 §2.4: sin FK a tenants a propósito, es el registro que sobrevive a la empresa. El índice único parcial es el
    // que impide dos eliminaciones abiertas; TenancyUnitOfWork lo reconoce por nombre.
    private static void ConfigureTenantDeletion(ModelBuilder modelBuilder)
    {
        var deletion = modelBuilder.Entity<TenantDeletion>();
        deletion.ToTable("tenant_deletions", "tenancy", table =>
            table.HasCheckConstraint("CK_tenant_deletions_status", "status IN ('Running','Failed','Completed')"));
        deletion.HasKey(value => value.Id);
        deletion.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        deletion.Property(value => value.TenantId)
            .HasColumnName("tenant_id")
            .HasConversion(id => id.Value, value => new TenantId(value));
        deletion.Property(value => value.Slug).HasColumnName("slug").HasMaxLength(Tenant.SlugMaxLength);
        deletion.Property(value => value.DisplayName).HasColumnName("display_name").HasMaxLength(120);
        deletion.Property(value => value.Note).HasColumnName("note").HasMaxLength(TenantDeletion.NoteMaxLength);
        deletion.Property(value => value.RequestedBy).HasColumnName("requested_by");
        deletion.Property(value => value.RequestedAt).HasColumnName("requested_at");
        deletion.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        deletion.Property(value => value.Attempts).HasColumnName("attempts");
        deletion.Property(value => value.LeaseUntil).HasColumnName("lease_until");
        deletion.Property(value => value.LastError).HasColumnName("last_error").HasMaxLength(TenantDeletion.LastErrorMaxLength);
        deletion.Property(value => value.CompletedAt).HasColumnName("completed_at");
        // Tarjeta 720: nullable y sin DEFAULT, un pod viejo no la nombra y sus eliminaciones quedan sin purga.
        deletion.Property(value => value.OutboxPurgeDueAt).HasColumnName("outbox_purge_due_at");
        deletion.Property(value => value.PurgedRows)
            .HasColumnName("purged_rows")
            .HasColumnType("jsonb")
            .HasConversion(
                rows => JsonSerializer.Serialize(rows, JsonSerializerOptions.Default),
                json => JsonSerializer.Deserialize<Dictionary<string, int>>(json, JsonSerializerOptions.Default)!);
        // Spec 2026-12-10 §2.4: el registro de la baja ante los proveedores; null mientras no corre.
        deletion.Property(value => value.ProviderOffboarding)
            .HasColumnName("provider_offboarding")
            .HasColumnType("jsonb")
            .HasConversion(
                entries => JsonSerializer.Serialize(entries, JsonSerializerOptions.Default),
                json => JsonSerializer.Deserialize<List<TenantDeletionProviderEntry>>(json, JsonSerializerOptions.Default)!);
        deletion.HasIndex(value => value.TenantId)
            .IsUnique()
            .HasFilter("status <> 'Completed'")
            .HasDatabaseName("IX_tenant_deletions_tenant_id_open");
        deletion.HasIndex(value => new { value.Status, value.LeaseUntil });
    }

    private static void ConfigureOutbox(ModelBuilder modelBuilder)
    {
        var message = modelBuilder.Entity<OutboxMessage>();
        message.ToTable("outbox_messages", "platform");
        message.HasKey(value => value.Id);
        message.Property(value => value.Id).HasColumnName("id");
        message.Property(value => value.EventName).HasColumnName("event_name").HasMaxLength(200);
        message.Property(value => value.PayloadJson)
            .HasColumnName("payload")
            .HasColumnType("jsonb");
        message.Property(value => value.CorrelationId)
            .HasColumnName("correlation_id")
            .HasMaxLength(100);
        message.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        message.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        message.Property(value => value.Attempts).HasColumnName("attempts");
        message.Property(value => value.LastError).HasColumnName("last_error");
        message.HasIndex(value => new { value.ProcessedAt, value.OccurredAt });
        // Lo usan los consumidores de cada módulo: filtran por event_name y ordenan por occurred_at; su "pendiente" es el
        // anti-join contra su inbox, no processed_at, así que el índice no puede ser parcial por processed_at.
        message.HasIndex(value => new { value.EventName, value.OccurredAt });
        // El consumidor de inventario básico del WMS ordena los mensajes de un mismo documento (misma correlation_id) y busca si hay uno
        // más viejo sin procesar. Migración normal (decisión del owner): las escrituras del outbox esperan mientras se construye.
        message.HasIndex(value => new { value.CorrelationId, value.OccurredAt }, "IX_outbox_messages_correlation_occurred");
    }

    private static void ConfigureInbox(ModelBuilder modelBuilder)
    {
        var inbox = modelBuilder.Entity<InboxMessage>();
        inbox.ToTable("inbox_messages", "platform");
        inbox.HasKey(value => new { value.Consumer, value.MessageId });
        inbox.Property(value => value.Consumer)
            .HasColumnName("consumer")
            .HasMaxLength(200);
        inbox.Property(value => value.MessageId).HasColumnName("message_id");
        inbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
    }

    private static void ConfigureTenantSettingsChangeLog(ModelBuilder modelBuilder)
    {
        var entry = modelBuilder.Entity<TenantSettingsChangeLogEntry>();
        entry.ToTable("tenant_settings_change_log", "tenancy");
        entry.HasKey(value => value.Id);
        entry.Property(value => value.Id).HasColumnName("id");
        entry.Property(value => value.TenantId).HasColumnName("tenant_id");
        entry.Property(value => value.EventId).HasColumnName("event_id");
        entry.Property(value => value.Version).HasColumnName("version");
        entry.Property(value => value.AppliedAt).HasColumnName("applied_at");
        entry.HasIndex(value => value.TenantId);
    }
}
