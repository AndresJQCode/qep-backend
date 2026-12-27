using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

public sealed class ProjectsDbContext(DbContextOptions<ProjectsDbContext> options)
    : DbContext(options)
{
    public const string Schema = "projects";

    /// <summary>La llave del índice único del nombre de un tipo de servicio: <c>lower(name)</c>, calculada por la base.</summary>
    internal const string ServiceTypeNormalizedName = "NormalizedName";

    internal const string ServiceTypeNameIndex = "IX_service_types_tenant_normalized_name";

    internal const string ServiceTypeDefaultIndex = "IX_service_types_tenant_default";

    /// <summary>El índice único parcial de «una cotización, un proyecto»: la red de la carrera entre dos creaciones.</summary>
    internal const string ProjectQuotationIndex = "IX_projects_tenant_quotation";

    /// <summary>El índice único del orden de la actividad de una historia: la red de la carrera entre dos escrituras de la misma historia.</summary>
    internal const string StoryActivityOrdinalIndex = "IX_project_story_activities_story_ordinal";

    /// <summary>El índice único de la clave de una historia en su proyecto: la red de la carrera entre dos altas.</summary>
    internal const string ProjectStoryNumberIndex = "IX_project_stories_project_number";

    /// <summary>El índice único de la posición de una épica en su proyecto: la red de la carrera entre dos altas de épica.</summary>
    internal const string ProjectEpicPositionIndex = "IX_project_epics_project_position";

    /// <summary>El índice único de «un cronómetro por persona»: la red de la carrera entre dos arranques de la misma persona. Completo y no
    /// parcial, porque la tabla sólo guarda cronómetros corriendo.</summary>
    internal const string StoryTimerMemberIndex = "IX_project_story_timers_tenant_member";

    /// <summary>El índice único parcial de «un hito, un cobro vivo»: (<c>project_id</c>, <c>milestone_id</c>) sin contar los anulados. Es la red de
    /// la carrera entre dos marcas; la primera defensa es el candado del consecutivo (spec 2026-12-22, tarjeta 633).</summary>
    internal const string LiveChargeMilestoneIndex = "IX_project_charges_live_milestone";

    /// <summary>El índice único parcial de «un soporte, un cobro vivo» por proyecto.</summary>
    internal const string LiveChargeSupportIndex = "IX_project_charges_live_support";

    /// <summary>El índice único parcial de «un solo borrador abierto por proyecto» (tarjeta 650), de cualquier <c>kind</c>: la red de la carrera
    /// entre dos borradores; la primera defensa es el candado del consecutivo.</summary>
    internal const string OpenDraftChargeIndex = "IX_project_charges_open_draft";

    /// <summary>El índice único del consecutivo de la empresa: la red de la carrera entre dos números iguales.</summary>
    internal const string ChargeNumberIndex = "IX_project_charges_tenant_number";

    // Tarjeta 664: el número del cliente no se repite entre las órdenes vigentes del proyecto.
    internal const string ClientPurchaseOrderNumberIndex = "IX_client_purchase_orders_live_number";

    /// <summary>La llave primaria de la exigencia quitada: dos quitas a la vez del mismo proyecto chocan aquí y es 422 <c>advance_not_pending</c>.</summary>
    internal const string AdvanceWaiverPrimaryKey = "PK_project_advance_waivers";

    internal const string AddedMilestonePhaseIndex = "IX_project_added_milestones_project_phase";

    internal const string RoleCostPrimaryKey = "PK_role_costs";

    // Dos confirmaciones a la vez del mismo borrador (tarjeta 651): las líneas chocan antes de que se revise la versión del cobro.
    internal const string ChargeLinePrimaryKey = "PK_project_charge_lines";

    // Confirmar un borrador que otra petición acaba de borrar: las líneas se quedan sin cobro antes de que se revise su versión.
    internal const string ChargeLineChargeForeignKey = "FK_project_charge_lines_project_charges_charge_id";

    /// <summary>La llave primaria de los ajustes de cobro (tarjeta 645): dos primeros guardados a la vez del mismo proyecto chocan aquí y son 412.</summary>
    internal const string BillingSettingsPrimaryKey = "PK_project_billing_settings";

    /// <summary>La llave primaria del equipo: red de seguridad. Con la llave foránea a los ajustes EF inserta primero el padre, así que el choque del primer guardado sale por la anterior.</summary>
    internal const string TeamMemberPrimaryKey = "PK_project_team_members";

    /// <summary>El consecutivo de la prefactura es de la empresa (tarjeta 658).</summary>
    internal const string PreInvoiceNumberIndex = "IX_project_pre_invoices_tenant_number";

    /// <summary>A lo sumo una prefactura vigente por cobro: la red detrás de la versión del cobro.</summary>
    internal const string LivePreInvoiceIndex = "IX_project_pre_invoices_live_charge";

    /// <summary>Las tres restricciones de las dependencias entre historias: la red de la carrera entre dos guardados, o entre un guardado y el
    /// borrado de la otra historia. Nombres explícitos: el que arma EF para la segunda foránea pasa de los 63 caracteres de Postgres.</summary>
    internal const string StoryDependencyPrimaryKey = "PK_project_story_dependencies";

    internal const string StoryDependencyStoryForeignKey = "FK_project_story_dependencies_story";

    internal const string StoryDependencyDependsOnForeignKey = "FK_project_story_dependencies_depends_on";

    public DbSet<ProjectRole> Roles => Set<ProjectRole>();

    public DbSet<ServiceType> ServiceTypes => Set<ServiceType>();

    public DbSet<ScopeTemplate> ScopeTemplates => Set<ScopeTemplate>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<ProjectEpic> ProjectEpics => Set<ProjectEpic>();

    public DbSet<ProjectStory> ProjectStories => Set<ProjectStory>();

    public DbSet<AcceptanceCriterion> StoryCriteria => Set<AcceptanceCriterion>();

    public DbSet<ProjectStoryActivity> StoryActivities => Set<ProjectStoryActivity>();

    public DbSet<TimeEntry> TimeEntries => Set<TimeEntry>();

    public DbSet<StoryTimer> StoryTimers => Set<StoryTimer>();

    public DbSet<ProjectCharge> Charges => Set<ProjectCharge>();

    public DbSet<ClientPurchaseOrder> ClientPurchaseOrders => Set<ClientPurchaseOrder>();

    public DbSet<ProjectChargeLine> ChargeLines => Set<ProjectChargeLine>();

    internal DbSet<ProjectChargeNumberCounter> ChargeNumberCounters => Set<ProjectChargeNumberCounter>();

    public DbSet<ProjectPreInvoiceLink> PreInvoiceLinks => Set<ProjectPreInvoiceLink>();

    internal DbSet<ProjectPreInvoiceNumberCounter> PreInvoiceNumberCounters => Set<ProjectPreInvoiceNumberCounter>();

    public DbSet<ProjectAdvanceWaiver> AdvanceWaivers => Set<ProjectAdvanceWaiver>();

    public DbSet<ProjectHoursNotice> HoursNotices => Set<ProjectHoursNotice>();

    public DbSet<ProjectStatusChange> StatusChanges => Set<ProjectStatusChange>();

    public DbSet<ProjectAddedMilestone> AddedMilestones => Set<ProjectAddedMilestone>();

    public DbSet<ProjectRoleCost> RoleCosts => Set<ProjectRoleCost>();

    public DbSet<ProjectBillingSettings> BillingSettings => Set<ProjectBillingSettings>();

    public DbSet<ProjectTeamMember> TeamMembers => Set<ProjectTeamMember>();

    internal DbSet<ProjectBillingCutMark> BillingCutMarks => Set<ProjectBillingCutMark>();

    internal DbSet<ProjectSupportNoticeMark> SupportNoticeMarks => Set<ProjectSupportNoticeMark>();

    internal DbSet<ProjectSupportNoticeWindowRow> SupportNoticeWindows => Set<ProjectSupportNoticeWindowRow>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    // Proyección de escritura de platform.outbox_messages (ExcludeFromMigrations): Tenancy es dueño de la tabla. Spec 2026-12-20 (rebanada 8).
    internal DbSet<ProjectsOutboxMessage> Outbox => Set<ProjectsOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureOutboxProjection(modelBuilder);
        ConfigureRole(modelBuilder);
        ConfigureRoleCost(modelBuilder);
        ConfigureServiceType(modelBuilder);
        ConfigureScopeTemplate(modelBuilder);
        ConfigureProject(modelBuilder);
        ConfigureEpic(modelBuilder);
        ConfigureStory(modelBuilder);
        ConfigureCriterion(modelBuilder);
        ConfigureStoryDependency(modelBuilder);
        ConfigureStoryActivity(modelBuilder);
        ConfigureTimeEntry(modelBuilder);
        ConfigureStoryTimer(modelBuilder);
        ConfigureCharge(modelBuilder);
        ConfigureClientPurchaseOrder(modelBuilder);
        ConfigureChargeLine(modelBuilder);
        ConfigureChargeNumberCounter(modelBuilder);
        ConfigurePreInvoice(modelBuilder);
        ConfigurePreInvoiceLink(modelBuilder);
        ConfigurePreInvoiceNumberCounter(modelBuilder);
        ConfigureAdvanceWaiver(modelBuilder);
        ConfigureHoursNotice(modelBuilder);
        ConfigureStatusChange(modelBuilder);
        ConfigureAddedMilestone(modelBuilder);
        ConfigureBillingSettings(modelBuilder);
        ConfigureBillingCutMark(modelBuilder);
        ConfigureSupportNoticeMark(modelBuilder);
        ConfigureSupportNoticeWindow(modelBuilder);
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<ProjectsOutboxMessage>();
        outbox.ToTable("outbox_messages", "platform", table => table.ExcludeFromMigrations());
        outbox.HasKey(value => value.Id);
        outbox.Property(value => value.Id).HasColumnName("id");
        outbox.Property(value => value.EventName).HasColumnName("event_name").HasMaxLength(200);
        outbox.Property(value => value.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
        outbox.Property(value => value.CorrelationId).HasColumnName("correlation_id").HasMaxLength(100);
        outbox.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        outbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        outbox.Property(value => value.Attempts).HasColumnName("attempts");
        outbox.Property(value => value.LastError).HasColumnName("last_error");
    }

    // Las opciones con que se lee y escribe el mapa other_rates.
    private static readonly JsonSerializerOptions OtherRatesJson = new(JsonSerializerDefaults.General);

    // Sin índice único sobre el nombre: el PUT reemplaza la lista entera, y intercambiar dos nombres en un guardado chocaría a mitad
    // del UPDATE fila por fila con un índice no diferible y saldría un name_taken falso. La unicidad la garantiza
    // ProjectRoleCatalog.Replace sobre la lista completa. El CHECK repite lo que el dominio ya valida, para que la base no dependa de
    // quien escribe. La tarifa base es hourly_rate con su moneda (currency, NULL si la escribió el binario viejo) y las demás monedas van en
    // other_rates (jsonb, {"USD": 35}, sin repetir la base): una sola cifra por moneda en un solo sitio, y un pod viejo que guarda hourly_rate
    // no deja otra copia vieja (spec 2026-12-22, tarjeta 713).
    private static void ConfigureRole(ModelBuilder modelBuilder)
    {
        var role = modelBuilder.Entity<ProjectRole>();
        role.ToTable("roles", Schema, table =>
        {
            table.HasCheckConstraint("CK_roles_hourly_rate", "hourly_rate >= 0");
            table.HasCheckConstraint("CK_roles_currency", "currency IS NULL OR currency ~ '^[A-Z]{3}$'");
        });
        role.HasKey(value => value.Id);
        role.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        role.Property(value => value.TenantId).HasColumnName("tenant_id");
        role.Property(value => value.Name).HasColumnName("name").HasMaxLength(ProjectRole.NameMaxLength);
        role.Property(value => value.HourlyRate).HasColumnName("hourly_rate").HasPrecision(14, 2);
        role.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3);
        role.Property(value => value.OtherRates)
            .HasColumnName("other_rates")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb")
            .HasConversion(
                new ValueConverter<IReadOnlyDictionary<string, decimal>, string>(
                    value => JsonSerializer.Serialize(value, OtherRatesJson),
                    text => JsonSerializer.Deserialize<Dictionary<string, decimal>>(text, OtherRatesJson)!),
                new ValueComparer<IReadOnlyDictionary<string, decimal>>(
                    (left, right) => JsonSerializer.Serialize(left, OtherRatesJson) == JsonSerializer.Serialize(right, OtherRatesJson),
                    value => JsonSerializer.Serialize(value, OtherRatesJson).GetHashCode(StringComparison.Ordinal),
                    value => JsonSerializer.Deserialize<Dictionary<string, decimal>>(JsonSerializer.Serialize(value, OtherRatesJson), OtherRatesJson)!));
        role.Property(value => value.IsArchived).HasColumnName("is_archived");
        role.Property(value => value.Position).HasColumnName("position");
        role.Property(value => value.CreatedAt).HasColumnName("created_at");
        role.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        role.HasIndex(value => new { value.TenantId, value.Position }).HasDatabaseName("IX_roles_tenant_position");
    }

    // El costo por hora de un rol (tarjeta 672), fuera de ProjectRole: nada que lea roles lo carga. La llave es rol, moneda y fecha, y dos altas
    // a la vez de la misma celda las separa. CASCADE por el purgador de un pod viejo, que no conoce la tabla y borra los roles.
    private static void ConfigureRoleCost(ModelBuilder modelBuilder)
    {
        var cost = modelBuilder.Entity<ProjectRoleCost>();
        cost.ToTable("role_costs", Schema, table =>
        {
            table.HasCheckConstraint("CK_role_costs_currency", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint("CK_role_costs_hourly_cost", "hourly_cost >= 0");
        });
        cost.HasKey(value => new { value.RoleId, value.Currency, value.EffectiveFrom }).HasName(RoleCostPrimaryKey);
        cost.Property(value => value.RoleId).HasColumnName("role_id");
        cost.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3);
        cost.Property(value => value.EffectiveFrom).HasColumnName("effective_from").HasColumnType("date");
        cost.Property(value => value.TenantId).HasColumnName("tenant_id");
        cost.Property(value => value.HourlyCost).HasColumnName("hourly_cost").HasPrecision(14, 2);
        cost.Property(value => value.CreatedAt).HasColumnName("created_at");
        cost.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        cost.HasIndex(value => value.TenantId).HasDatabaseName("IX_role_costs_tenant_id");
        cost.HasOne<ProjectRole>().WithMany().HasForeignKey(value => value.RoleId).OnDelete(DeleteBehavior.Cascade);
    }

    // Sin FK a catalog (otro esquema): la variante es una referencia blanda y el tipo guarda su foto para pintarse si desaparece. El
    // nombre es único entre activos y archivados (índice sobre lower(name), como las listas de precios de Catalog) y a lo sumo un tipo
    // por tenant es el de por defecto (índice único parcial).
    private static void ConfigureServiceType(ModelBuilder modelBuilder)
    {
        var type = modelBuilder.Entity<ServiceType>();
        type.ToTable("service_types", Schema);
        type.HasKey(value => value.Id);
        type.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        type.Property(value => value.TenantId).HasColumnName("tenant_id");
        type.Property(value => value.Name).HasColumnName("name").HasMaxLength(ServiceType.NameMaxLength);
        type.Property<string>(ServiceTypeNormalizedName)
            .HasColumnName("normalized_name")
            .HasMaxLength(ServiceType.NameMaxLength)
            .HasComputedColumnSql("lower(name)", stored: true);
        type.OwnsOne(value => value.Variant, variant =>
        {
            variant.Property(value => value.VariantId).HasColumnName("variant_id");
            variant.Property(value => value.ProductId).HasColumnName("product_id");
            variant.Property(value => value.Name).HasColumnName("variant_name").HasMaxLength(ServiceVariantSnapshot.NameMaxLength);
            variant.Property(value => value.Code).HasColumnName("variant_code").HasMaxLength(ServiceVariantSnapshot.CodeMaxLength);
        });
        type.Navigation(value => value.Variant).IsRequired();
        type.Property(value => value.IsDefault).HasColumnName("is_default");
        type.Property(value => value.IsArchived).HasColumnName("is_archived");
        type.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        type.Property(value => value.CreatedAt).HasColumnName("created_at");
        type.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        type.HasIndex(nameof(ServiceType.TenantId), ServiceTypeNormalizedName).IsUnique().HasDatabaseName(ServiceTypeNameIndex);
        type.HasIndex(value => value.TenantId).IsUnique().HasDatabaseName(ServiceTypeDefaultIndex).HasFilter("is_default");
    }

    // El contenido es jsonb y no tablas: es una foto que viaja y se reemplaza entera y nunca se consulta por campo (calco de ConfigureProject
    // de QuotationsDbContext). Es un record con listas, así que el comparador también va por el JSON.
    private static void ConfigureScopeTemplate(ModelBuilder modelBuilder)
    {
        var json = ScopeTemplateContent.JsonOptions;
        var template = modelBuilder.Entity<ScopeTemplate>();
        template.ToTable("scope_templates", Schema);
        template.HasKey(value => value.Id);
        template.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        template.Property(value => value.TenantId).HasColumnName("tenant_id");
        template.Property(value => value.Name).HasColumnName("name").HasMaxLength(ScopeTemplateLimits.NameMaxLength);
        template.Property(value => value.Content)
            .HasColumnName("content")
            .HasColumnType("jsonb")
            .HasConversion(
                new ValueConverter<ScopeTemplateContent, string>(
                    value => JsonSerializer.Serialize(value, json),
                    text => JsonSerializer.Deserialize<ScopeTemplateContent>(text, json)!),
                new ValueComparer<ScopeTemplateContent>(
                    (left, right) => JsonSerializer.Serialize(left, json) == JsonSerializer.Serialize(right, json),
                    value => JsonSerializer.Serialize(value, json).GetHashCode(StringComparison.Ordinal),
                    value => JsonSerializer.Deserialize<ScopeTemplateContent>(JsonSerializer.Serialize(value, json), json)!));
        template.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        template.Property(value => value.CreatedAt).HasColumnName("created_at");
        template.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        template.HasIndex(value => value.TenantId).HasDatabaseName("IX_scope_templates_tenant");
    }

    // Sin CHECK sobre status ni column: agregar un valor después sería una migración de contrato. La cotización y el cliente son
    // referencias blandas (otros esquemas) y el cliente además se guarda como foto de texto. El alcance cotizado es jsonb: una foto
    // inmutable que nunca se consulta por campo (calco de ConfigureScopeTemplate). Las épicas y las historias son filas porque las
    // rebanadas siguientes las mueven, asignan y cuentan una por una.
    private static void ConfigureProject(ModelBuilder modelBuilder)
    {
        var json = QuotedScope.JsonOptions;
        var project = modelBuilder.Entity<Project>();
        project.ToTable("projects", Schema);
        project.HasKey(value => value.Id);
        project.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        project.Property(value => value.TenantId).HasColumnName("tenant_id");
        project.Property(value => value.Name).HasColumnName("name").HasMaxLength(Project.NameMaxLength);
        project.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        project.Property(value => value.CustomerId).HasColumnName("customer_id");
        project.Property(value => value.CustomerName).HasColumnName("customer_name").HasMaxLength(Project.CustomerNameMaxLength);
        project.Property(value => value.QuotationId).HasColumnName("quotation_id");
        project.Property(value => value.QuotationNumber).HasColumnName("quotation_number").HasMaxLength(20);
        project.Property(value => value.ResponsibleMemberId).HasColumnName("responsible_member_id");
        project.Property(value => value.PausedAt).HasColumnName("paused_at");
        project.Property(value => value.PausedByMemberId).HasColumnName("paused_by_member_id");
        project.Property(value => value.BaselineSetAt).HasColumnName("baseline_set_at");
        project.Property(value => value.BaselineSetByMemberId).HasColumnName("baseline_set_by_member_id");
        project.Property(value => value.BaselineEndsOn).HasColumnName("baseline_ends_on").HasColumnType("date");
        project.Property(value => value.QuotedScope)
            .HasColumnName("quoted_scope")
            .HasColumnType("jsonb")
            .HasConversion(
                new ValueConverter<QuotedScope?, string?>(
                    value => value == null ? null : JsonSerializer.Serialize(value, json),
                    text => text == null ? null : JsonSerializer.Deserialize<QuotedScope>(text, json)),
                new ValueComparer<QuotedScope?>(
                    (left, right) => JsonSerializer.Serialize(left, json) == JsonSerializer.Serialize(right, json),
                    value => JsonSerializer.Serialize(value, json).GetHashCode(StringComparison.Ordinal),
                    value => value == null ? null : JsonSerializer.Deserialize<QuotedScope>(JsonSerializer.Serialize(value, json), json)));
        project.Property(value => value.ClosedOn).HasColumnName("closed_on").HasColumnType("date");
        project.Property(value => value.ClosingNote).HasColumnName("closing_note").HasMaxLength(Project.ClosingNoteMaxLength);
        project.Property(value => value.CancelledAt).HasColumnName("cancelled_at");
        project.Property(value => value.CancelReason).HasColumnName("cancel_reason").HasMaxLength(Project.CancelReasonMaxLength);
        project.Property(value => value.LastStoryNumber).HasColumnName("last_story_number").HasDefaultValue(0);
        project.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        project.Property(value => value.CreatedAt).HasColumnName("created_at");
        project.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        project.Ignore(value => value.OutOfScopeCount);
        project.Ignore(value => value.StoriesDone);
        project.Ignore(value => value.StoriesOpen);
        project.Ignore(value => value.IsFinished);
        project.Ignore(value => value.AvailableOptionalPhases);
        // Calculada: sin esto EF la toma por una navegación.
        project.Ignore(value => value.ScheduleBaseline);
        project.HasIndex(value => new { value.TenantId, value.QuotationId })
            .IsUnique()
            .HasFilter("quotation_id IS NOT NULL")
            .HasDatabaseName(ProjectQuotationIndex);
        project.HasIndex(value => new { value.TenantId, value.Status }).HasDatabaseName("IX_projects_tenant_status");
        project.HasMany(value => value.Epics)
            .WithOne()
            .HasForeignKey(epic => epic.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
        project.Navigation(value => value.Epics).UsePropertyAccessMode(PropertyAccessMode.Field);
        project.HasMany(value => value.Stories)
            .WithOne()
            .HasForeignKey(story => story.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
        project.Navigation(value => value.Stories).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureEpic(ModelBuilder modelBuilder)
    {
        var epic = modelBuilder.Entity<ProjectEpic>();
        epic.ToTable("project_epics", Schema);
        epic.HasKey(value => value.Id);
        epic.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        epic.Property(value => value.TenantId).HasColumnName("tenant_id");
        epic.Property(value => value.ProjectId).HasColumnName("project_id");
        epic.Property(value => value.Name).HasColumnName("name").HasMaxLength(ProjectEpic.NameMaxLength);
        epic.Property(value => value.Position).HasColumnName("position");
        epic.Property(value => value.SourcePhaseId).HasColumnName("source_phase_id");
        epic.Property(value => value.DeliveryAcceptedOn).HasColumnName("delivery_accepted_on").HasColumnType("date");
        epic.Property(value => value.DeliveryAcceptedByName)
            .HasColumnName("delivery_accepted_by_name")
            .HasMaxLength(PhaseDelivery.AcceptedByNameMaxLength);
        epic.Property(value => value.DeliveryNote).HasColumnName("delivery_note").HasMaxLength(PhaseDelivery.NoteMaxLength);
        epic.Property(value => value.DeliveryRecordedByMemberId).HasColumnName("delivery_recorded_by_member_id");
        epic.Property(value => value.DeliveryRecordedAt).HasColumnName("delivery_recorded_at");
        epic.Ignore(value => value.Delivery);
        epic.Ignore(value => value.IsDelivered);
        epic.HasIndex(value => new { value.ProjectId, value.Position })
            .IsUnique()
            .HasDatabaseName(ProjectEpicPositionIndex);
    }

    // La FK a la épica es NoAction: la rebanada que quita épicas decide qué pasa con sus historias. La clave HU-n no se mapea: sale del número.
    private static void ConfigureStory(ModelBuilder modelBuilder)
    {
        var story = modelBuilder.Entity<ProjectStory>();
        story.ToTable("project_stories", Schema);
        story.HasKey(value => value.Id);
        story.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        story.Property(value => value.TenantId).HasColumnName("tenant_id");
        story.Property(value => value.ProjectId).HasColumnName("project_id");
        story.Property(value => value.EpicId).HasColumnName("epic_id");
        story.Property(value => value.Number).HasColumnName("number");
        story.Property(value => value.Title).HasColumnName("title").HasMaxLength(ProjectStory.TitleMaxLength);
        story.Property(value => value.Column).HasColumnName("column").HasConversion<string>().HasMaxLength(16);
        story.Property(value => value.AssigneeMemberId).HasColumnName("assignee_member_id");
        story.Property(value => value.SourceItemId).HasColumnName("source_item_id");
        story.Property(value => value.ServiceTypeId).HasColumnName("service_type_id");
        story.Property(value => value.OutOfScope).HasColumnName("out_of_scope");
        story.Property(value => value.Description).HasColumnName("description").HasMaxLength(ProjectStory.DescriptionMaxLength);
        story.Property(value => value.StartDate).HasColumnName("start_date").HasColumnType("date");
        story.Property(value => value.DueDate).HasColumnName("due_date").HasColumnType("date");
        story.Property(value => value.BaselineStartDate).HasColumnName("baseline_start_date").HasColumnType("date");
        story.Property(value => value.BaselineDueDate).HasColumnName("baseline_due_date").HasColumnType("date");
        story.Property(value => value.ActivityCount).HasColumnName("activity_count").HasDefaultValue(0);
        story.Property(value => value.CreatedAt).HasColumnName("created_at");
        story.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        story.Ignore(value => value.Key);
        story.HasOne<ProjectEpic>().WithMany().HasForeignKey(value => value.EpicId).OnDelete(DeleteBehavior.NoAction);
        story.HasIndex(value => new { value.ProjectId, value.Number })
            .IsUnique()
            .HasDatabaseName(ProjectStoryNumberIndex);
        story.HasIndex(value => new { value.TenantId, value.ProjectId }).HasDatabaseName("IX_project_stories_tenant_project");
        // Un criterio no existe sin su historia: quitarlo del arreglo lo borra por huérfano.
        story.HasMany(value => value.Criteria)
            .WithOne()
            .HasForeignKey(criterion => criterion.StoryId)
            .OnDelete(DeleteBehavior.Cascade);
        story.Navigation(value => value.Criteria).UsePropertyAccessMode(PropertyAccessMode.Field);
        story.HasMany(value => value.Dependencies)
            .WithOne()
            .HasForeignKey(dependency => dependency.StoryId)
            .HasConstraintName(StoryDependencyStoryForeignKey)
            .OnDelete(DeleteBehavior.Cascade);
        story.Navigation(value => value.Dependencies).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    // Sin índice único sobre (story_id, position): reordenar en un PUT chocaría a mitad del UPDATE fila por fila (el mismo motivo que
    // ConfigureRole); el orden lo garantiza el dominio.
    private static void ConfigureCriterion(ModelBuilder modelBuilder)
    {
        var criterion = modelBuilder.Entity<AcceptanceCriterion>();
        criterion.ToTable("project_story_criteria", Schema);
        criterion.HasKey(value => value.Id);
        criterion.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        criterion.Property(value => value.TenantId).HasColumnName("tenant_id");
        criterion.Property(value => value.StoryId).HasColumnName("story_id");
        criterion.Property(value => value.Position).HasColumnName("position");
        criterion.Property(value => value.Text).HasColumnName("text").HasMaxLength(AcceptanceCriterion.TextMaxLength);
        criterion.Property(value => value.Done).HasColumnName("done");
        criterion.HasIndex(value => value.StoryId).HasDatabaseName("IX_project_story_criteria_story");
    }

    // Las dos foráneas en CASCADE y no NoAction: durante el despliegue un pod viejo borra historias, o purga una empresa, sin conocer la tabla.
    private static void ConfigureStoryDependency(ModelBuilder modelBuilder)
    {
        var dependency = modelBuilder.Entity<StoryDependency>();
        dependency.ToTable("project_story_dependencies", Schema);
        dependency.HasKey(value => new { value.StoryId, value.DependsOnStoryId }).HasName(StoryDependencyPrimaryKey);
        dependency.Property(value => value.StoryId).HasColumnName("story_id");
        dependency.Property(value => value.DependsOnStoryId).HasColumnName("depends_on_story_id");
        dependency.Property(value => value.TenantId).HasColumnName("tenant_id");
        dependency.HasOne<ProjectStory>()
            .WithMany()
            .HasForeignKey(value => value.DependsOnStoryId)
            .HasConstraintName(StoryDependencyDependsOnForeignKey)
            .OnDelete(DeleteBehavior.Cascade);
        dependency.HasIndex(value => value.DependsOnStoryId).HasDatabaseName("IX_project_story_dependencies_depends_on");
    }

    // Append-only (calco de ConfigureHistory de Pipeline). La FK a la historia es NoAction y sin navegación: la rebanada que quita historias
    // decide qué pasa con su actividad (mismo criterio que la FK de la épica). Sin CHECK sobre kind ni las columnas: un valor nuevo
    // sería una migración de contrato.
    private static void ConfigureStoryActivity(ModelBuilder modelBuilder)
    {
        var activity = modelBuilder.Entity<ProjectStoryActivity>();
        activity.ToTable("project_story_activities", Schema);
        activity.HasKey(value => value.Id);
        activity.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        activity.Property(value => value.TenantId).HasColumnName("tenant_id");
        activity.Property(value => value.ProjectId).HasColumnName("project_id");
        activity.Property(value => value.StoryId).HasColumnName("story_id");
        activity.Property(value => value.Ordinal).HasColumnName("ordinal");
        activity.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        activity.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        activity.Property(value => value.ActorMemberId).HasColumnName("actor_member_id");
        activity.Property(value => value.FromColumn).HasColumnName("from_column").HasConversion<string>().HasMaxLength(16);
        activity.Property(value => value.ToColumn).HasColumnName("to_column").HasConversion<string>().HasMaxLength(16);
        activity.Property(value => value.FromMemberId).HasColumnName("from_member_id");
        activity.Property(value => value.ToMemberId).HasColumnName("to_member_id");
        activity.HasOne<ProjectStory>().WithMany().HasForeignKey(value => value.StoryId).OnDelete(DeleteBehavior.NoAction);
        activity.HasIndex(value => new { value.StoryId, value.Ordinal }).IsUnique().HasDatabaseName(StoryActivityOrdinalIndex);
        activity.HasIndex(value => new { value.TenantId, value.StoryId }).HasDatabaseName("IX_project_story_activities_tenant_story");
    }

    // El registro de tiempo vive fuera del agregado (calco de ConfigureStoryActivity): FK a la historia sin navegación y sin cascada, así
    // que borrar una historia con registros choca con la base y no los pierde en silencio. El CHECK repite lo que el dominio ya valida,
    // para que la base no dependa de quien escribe (calco de CK_roles_hourly_rate). Tarjeta 647: billable y charge_id. A un registro lo reclama a lo sumo
    // un cobro (charge_id: una columna, un valor) y sólo si es facturable (CK_project_time_entries_claim). La FK es SET NULL y no NO ACTION: el purgador de la
    // empresa borra los cobros ANTES que los registros (y un pod viejo también), y con NO ACTION ese orden fallaría.
    private static void ConfigureTimeEntry(ModelBuilder modelBuilder)
    {
        var entry = modelBuilder.Entity<TimeEntry>();
        entry.ToTable("project_time_entries", Schema, table =>
        {
            table.HasCheckConstraint("CK_project_time_entries_minutes", "minutes >= 1");
            table.HasCheckConstraint("CK_project_time_entries_claim", "billable OR charge_id IS NULL");
        });
        entry.HasKey(value => value.Id);
        entry.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        entry.Property(value => value.TenantId).HasColumnName("tenant_id");
        entry.Property(value => value.ProjectId).HasColumnName("project_id");
        entry.Property(value => value.StoryId).HasColumnName("story_id");
        entry.Property(value => value.MemberId).HasColumnName("member_id");
        entry.Property(value => value.Date).HasColumnName("date").HasColumnType("date");
        entry.Property(value => value.Minutes).HasColumnName("minutes").HasColumnType("integer");
        entry.Property(value => value.Note).HasColumnName("note").HasMaxLength(TimeEntry.NoteMaxLength);
        entry.Property(value => value.Source).HasColumnName("source").HasConversion<string>().HasMaxLength(16);
        // El valor por defecto de la base es para el pod viejo, que inserta sin nombrar la columna. ValueGeneratedNever: con un default true EF
        // trataría un false como «sin valor», lo omitiría al insertar y la base lo volvería true.
        entry.Property(value => value.Billable).HasColumnName("billable").HasDefaultValue(true).ValueGeneratedNever();
        entry.Property(value => value.ChargeId).HasColumnName("charge_id");
        entry.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        entry.Property(value => value.CreatedAt).HasColumnName("created_at");
        entry.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        entry.HasOne<ProjectStory>().WithMany().HasForeignKey(value => value.StoryId).OnDelete(DeleteBehavior.NoAction);
        entry.HasOne<ProjectCharge>().WithMany().HasForeignKey(value => value.ChargeId).OnDelete(DeleteBehavior.SetNull);
        entry.HasIndex(value => value.ChargeId).HasFilter("charge_id IS NOT NULL").HasDatabaseName("IX_project_time_entries_charge");
        entry.HasIndex(value => new { value.TenantId, value.StoryId }).HasDatabaseName("IX_project_time_entries_tenant_story");
        entry.HasIndex(value => new { value.TenantId, value.ProjectId }).HasDatabaseName("IX_project_time_entries_tenant_project");
    }

    // La fila sólo existe mientras el cronómetro corre: detenerlo la borra y crea el registro. Por eso el índice único de la persona es
    // completo y no parcial, y «un cronómetro por persona» lo garantiza la base.
    private static void ConfigureStoryTimer(ModelBuilder modelBuilder)
    {
        var timer = modelBuilder.Entity<StoryTimer>();
        timer.ToTable("project_story_timers", Schema);
        timer.HasKey(value => value.Id);
        timer.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        timer.Property(value => value.TenantId).HasColumnName("tenant_id");
        timer.Property(value => value.ProjectId).HasColumnName("project_id");
        timer.Property(value => value.StoryId).HasColumnName("story_id");
        timer.Property(value => value.MemberId).HasColumnName("member_id");
        timer.Property(value => value.StartedAt).HasColumnName("started_at");
        // Sin índice: la tabla guarda a lo sumo un cronómetro por persona. Sólo la escribe el UPDATE condicional del job (TimerRunningLongStore).
        timer.Property(value => value.RunningLongNotifiedAt).HasColumnName("running_long_notified_at").HasColumnType("timestamptz");
        timer.HasOne<ProjectStory>().WithMany().HasForeignKey(value => value.StoryId).OnDelete(DeleteBehavior.NoAction);
        timer.HasIndex(value => new { value.TenantId, value.MemberId }).IsUnique().HasDatabaseName(StoryTimerMemberIndex);
    }

    // El cobro vive fuera del agregado Project (calco de ConfigureTimeEntry): FK al proyecto sin navegación y sin cascada, así que la
    // eliminación de la empresa borra los cobros antes que los proyectos. kind y status por nombre y sin CHECK: un valor nuevo sería una
    // migración de contrato. El hito es una referencia blanda al plan congelado en la cotización (otro esquema), sin FK. Total no se
    // guarda: es base + IVA.
    private static void ConfigureCharge(ModelBuilder modelBuilder)
    {
        var charge = modelBuilder.Entity<ProjectCharge>();
        charge.ToTable("project_charges", Schema);
        charge.HasKey(value => value.Id);
        charge.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        charge.Property(value => value.TenantId).HasColumnName("tenant_id");
        charge.Property(value => value.ProjectId).HasColumnName("project_id");
        charge.Property(value => value.Number).HasColumnName("number").HasColumnType("bigint");
        charge.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        charge.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        charge.Property(value => value.Concept).HasColumnName("concept").HasMaxLength(ProjectCharge.ConceptMaxLength);
        charge.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3);
        charge.Property(value => value.Base).HasColumnName("base").HasPrecision(18, 2);
        charge.Property(value => value.TaxableBase).HasColumnName("taxable_base").HasPrecision(18, 2);
        charge.Property(value => value.ExemptBase).HasColumnName("exempt_base").HasPrecision(18, 2);
        charge.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasPrecision(18, 2);
        charge.Property(value => value.PeriodFrom).HasColumnName("period_from").HasColumnType("date");
        charge.Property(value => value.PeriodTo).HasColumnName("period_to").HasColumnType("date");
        charge.Property(value => value.MilestoneId).HasColumnName("milestone_id");
        // Tarjeta 668: la nota para el cliente. Nula en las filas que ya existen y en lo que escribe un pod viejo.
        charge.Property(value => value.ClientNote).HasColumnName("client_note").HasMaxLength(ProjectCharge.ClientNoteMaxLength);
        charge.Ignore(value => value.IsByHours);
        // Tarjeta 664: la orden de compra del cliente, referencia blanda sin FK como advance_charge_id (una orden no se borra).
        charge.Property(value => value.PurchaseOrderId).HasColumnName("purchase_order_id");
        charge.Property(value => value.VoidReason).HasColumnName("void_reason").HasMaxLength(ProjectCharge.ReasonMaxLength);
        charge.Property(value => value.VoidedAt).HasColumnName("voided_at");
        // Tarjeta 635: la factura a mano y el pago. Todo admite nulo (sin factura, sin pago). invoice_source por nombre y sin CHECK, como los
        // demás enums del módulo; el motivo y la fecha de quitar la factura se conservan porque la auditoría sólo lleva nombres de campos.
        charge.Property(value => value.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(ProjectCharge.InvoiceNumberMaxLength);
        charge.Property(value => value.InvoiceIssuedOn).HasColumnName("invoice_issued_on").HasColumnType("date");
        charge.Property(value => value.InvoiceSource).HasColumnName("invoice_source").HasConversion<string>().HasMaxLength(16);
        charge.Property(value => value.InvoiceRemovedReason).HasColumnName("invoice_removed_reason").HasMaxLength(ProjectCharge.ReasonMaxLength);
        charge.Property(value => value.InvoiceRemovedAt).HasColumnName("invoice_removed_at");
        charge.Property(value => value.PaidOn).HasColumnName("paid_on").HasColumnType("date");
        charge.Property(value => value.PaymentNote).HasColumnName("payment_note").HasMaxLength(ProjectCharge.PaymentNoteMaxLength);
        charge.Property(value => value.CreatedByMemberId).HasColumnName("created_by_member_id");
        // Tarjeta 817: referencia blanda a la membresía, sin FK ni índice, como created_by_member_id.
        charge.Property(value => value.InvoicedResponsibleMemberId).HasColumnName("invoiced_responsible_member_id");
        charge.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        charge.Property(value => value.CreatedAt).HasColumnName("created_at");
        charge.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        charge.Ignore(value => value.Total);
        charge.Ignore(value => value.IsOpenDraft);
        charge.Ignore(value => value.CanEditInvoice);
        charge.Ignore(value => value.CanRemoveInvoice);
        charge.Ignore(value => value.CanMarkPaid);
        charge.Ignore(value => value.CanEditPayment);
        charge.Ignore(value => value.CanRemovePayment);
        charge.Ignore(value => value.CanChargeAgain);
        charge.Ignore(value => value.CanChargeOnEvent);
        charge.Ignore(value => value.WasBornVoided);
        charge.Ignore(value => value.CanRespondPreInvoice);
        charge.Ignore(value => value.CanSendPreInvoice);
        charge.Ignore(value => value.LatestPreInvoice);
        charge.Ignore(value => value.CanEditLines);
        charge.Ignore(value => value.CanConfirm);
        charge.Ignore(value => value.CanDelete);
        // Tarjeta 651: lo desmarcado del borrador y lo que se congela al confirmar. El default es para las filas que ya existen y para el pod
        // viejo, que inserta sin nombrar la columna. billing_company_id es referencia blanda (CompanyReferenceLock).
        const string excludedEntryIds = "_excludedEntryIds";
        charge.Ignore(value => value.ExcludedEntryIds);
        charge.Property<List<Guid>>(excludedEntryIds)
            .HasField(excludedEntryIds)
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("excluded_entry_ids")
            .HasColumnType("uuid[]")
            .HasDefaultValueSql("'{}'")
            .ValueGeneratedNever();
        // Lo descontado del anticipo (tarjeta 655). Con valor por defecto para que un pod viejo, que inserta sin nombrar la columna, no falle
        // durante el despliegue; el agregado siempre la manda. El cobro del anticipo es una referencia blanda, sin FK, como milestone_id.
        charge.Property(value => value.AdvanceApplied)
            .HasColumnName("advance_applied")
            .HasPrecision(18, 2)
            .HasDefaultValue(0m)
            .ValueGeneratedNever();
        charge.Property(value => value.AdvanceChargeId).HasColumnName("advance_charge_id");
        charge.Property(value => value.BillingCompanyId).HasColumnName("billing_company_id");
        charge.Property(value => value.BillingCompanyName)
            .HasColumnName("billing_company_name")
            .HasMaxLength(ProjectCharge.BillingCompanyNameMaxLength);
        charge.Property(value => value.BillingChargesVat).HasColumnName("billing_charges_vat");
        var json = QuotedScope.JsonOptions;
        charge.Property(value => value.Phases)
            .HasColumnName("phases")
            .HasColumnType("jsonb")
            .HasConversion(
                new ValueConverter<IReadOnlyList<ChargeDraftPhase>?, string?>(
                    value => value == null ? null : JsonSerializer.Serialize(value, json),
                    text => text == null ? null : JsonSerializer.Deserialize<List<ChargeDraftPhase>>(text, json)),
                new ValueComparer<IReadOnlyList<ChargeDraftPhase>?>(
                    (left, right) => JsonSerializer.Serialize(left, json) == JsonSerializer.Serialize(right, json),
                    value => JsonSerializer.Serialize(value, json).GetHashCode(StringComparison.Ordinal),
                    value => value == null ? null : JsonSerializer.Deserialize<List<ChargeDraftPhase>>(JsonSerializer.Serialize(value, json), json)));
        // Tarjeta 731: la base de cada tasa gravada del hito, nula en las filas de antes y en las que inserta un pod viejo sin nombrar la columna.
        charge.Property(value => value.TaxedBases)
            .HasColumnName("taxed_bases")
            .HasColumnType("jsonb")
            .HasConversion(
                new ValueConverter<IReadOnlyList<ProjectTaxedBase>?, string?>(
                    value => value == null ? null : JsonSerializer.Serialize(value, json),
                    text => text == null ? null : JsonSerializer.Deserialize<List<ProjectTaxedBase>>(text, json)),
                new ValueComparer<IReadOnlyList<ProjectTaxedBase>?>(
                    (left, right) => JsonSerializer.Serialize(left, json) == JsonSerializer.Serialize(right, json),
                    value => JsonSerializer.Serialize(value, json).GetHashCode(StringComparison.Ordinal),
                    value => value == null ? null : JsonSerializer.Deserialize<List<ProjectTaxedBase>>(JsonSerializer.Serialize(value, json), json)));
        charge.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.NoAction);
        // Las prefacturas son del agregado del cobro (tarjeta 658), como el equipo de los ajustes. CASCADE porque la fila no significa nada sin
        // su cobro y porque el purgador de un pod viejo no conoce la tabla y borra los cobros.
        charge.HasMany(value => value.PreInvoices)
            .WithOne()
            .HasForeignKey(value => value.ChargeId)
            .OnDelete(DeleteBehavior.Cascade);
        charge.Navigation(value => value.PreInvoices).UsePropertyAccessMode(PropertyAccessMode.Field);
        charge.HasIndex(value => new { value.ProjectId, value.MilestoneId })
            .IsUnique()
            .HasFilter("milestone_id IS NOT NULL AND status <> 'Voided'")
            .HasDatabaseName(LiveChargeMilestoneIndex);
        charge.HasIndex(value => value.ProjectId)
            .IsUnique()
            .HasFilter("kind = 'Support' AND status <> 'Voided'")
            .HasDatabaseName(LiveChargeSupportIndex);
        // Con nombre: sobre project_id ya está el índice del soporte y EF guarda uno sólo por cada lista de columnas sin nombre.
        charge.HasIndex(value => value.ProjectId, OpenDraftChargeIndex)
            .IsUnique()
            .HasFilter("status = 'Draft'")
            .HasDatabaseName(OpenDraftChargeIndex);
        charge.HasIndex(value => new { value.TenantId, value.Number }).IsUnique().HasDatabaseName(ChargeNumberIndex);
        charge.HasIndex(value => new { value.TenantId, value.ProjectId }).HasDatabaseName("IX_project_charges_tenant_project");
    }

    // Las líneas congeladas viven fuera del agregado del cobro (tarjeta 651, calco de ConfigureTimeEntry). CASCADE porque la fila no significa
    // nada sin su cobro y porque el purgador de un pod viejo no conoce la tabla y borra los cobros. Sin FK a la hora ni a la historia: anulado el
    // cobro la hora se puede borrar, y la línea queda como historial.
    private static void ConfigureChargeLine(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<ProjectChargeLine>();
        line.ToTable("project_charge_lines", Schema);
        line.HasKey(value => new { value.ChargeId, value.TimeEntryId });
        line.Property(value => value.ChargeId).HasColumnName("charge_id").ValueGeneratedNever();
        line.Property(value => value.TimeEntryId).HasColumnName("time_entry_id").ValueGeneratedNever();
        line.Property(value => value.TenantId).HasColumnName("tenant_id");
        line.Property(value => value.StoryId).HasColumnName("story_id");
        line.Property(value => value.StoryNumber).HasColumnName("story_number");
        line.Property(value => value.StoryTitle).HasColumnName("story_title").HasMaxLength(ProjectChargeLine.StoryTitleMaxLength);
        line.Property(value => value.EpicId).HasColumnName("epic_id");
        line.Property(value => value.MemberId).HasColumnName("member_id");
        line.Property(value => value.RoleId).HasColumnName("role_id");
        line.Property(value => value.RoleName).HasColumnName("role_name").HasMaxLength(ProjectChargeLine.RoleNameMaxLength);
        line.Property(value => value.Date).HasColumnName("date").HasColumnType("date");
        line.Property(value => value.Minutes).HasColumnName("minutes").HasColumnType("integer");
        line.Property(value => value.HourlyRate).HasColumnName("hourly_rate").HasPrecision(14, 2);
        line.Property(value => value.RateSource).HasColumnName("rate_source").HasConversion<string>().HasMaxLength(16);
        line.Property(value => value.ServiceTypeId).HasColumnName("service_type_id");
        line.Property(value => value.ServiceTypeName)
            .HasColumnName("service_type_name")
            .HasMaxLength(ProjectChargeLine.ServiceTypeNameMaxLength);
        line.Property(value => value.TaxPercentage).HasColumnName("tax_percentage");
        line.Property(value => value.Value).HasColumnName("value").HasPrecision(18, 2);
        line.Property(value => value.Late).HasColumnName("late");
        line.HasOne<ProjectCharge>().WithMany().HasForeignKey(value => value.ChargeId).OnDelete(DeleteBehavior.Cascade);
    }

    // La exigencia quitada vive fuera del agregado (tarjeta 638). La llave primaria es el proyecto: a lo sumo una por proyecto, y dos quitas a
    // la vez las separa la base (PK_project_advance_waivers). CASCADE porque la fila no significa nada sin su proyecto y porque el purgador de
    // un pod viejo no conoce la tabla y borra los proyectos. No guarda quién: queda en la auditoría.
    private static void ConfigureAdvanceWaiver(ModelBuilder modelBuilder)
    {
        var waiver = modelBuilder.Entity<ProjectAdvanceWaiver>();
        waiver.ToTable("project_advance_waivers", Schema);
        waiver.HasKey(value => value.ProjectId).HasName(AdvanceWaiverPrimaryKey);
        waiver.Property(value => value.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        waiver.Property(value => value.TenantId).HasColumnName("tenant_id");
        waiver.Property(value => value.Reason).HasColumnName("reason").HasMaxLength(ProjectAdvanceWaiver.ReasonMaxLength);
        waiver.Property(value => value.WaivedAt).HasColumnName("waived_at");
        waiver.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    // El nivel avisado del consumo de horas (tarjeta 790), fuera del agregado para no subir la versión del proyecto. La llave es el proyecto:
    // una fila por proyecto. CASCADE porque la fila no significa nada sin su proyecto y porque el purgador de un pod viejo no conoce la tabla y
    // borra los proyectos.
    private static void ConfigureHoursNotice(ModelBuilder modelBuilder)
    {
        var notice = modelBuilder.Entity<ProjectHoursNotice>();
        notice.ToTable("project_hours_notices", Schema);
        notice.HasKey(value => value.ProjectId);
        notice.Property(value => value.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        notice.Property(value => value.TenantId).HasColumnName("tenant_id");
        notice.Property(value => value.Level).HasColumnName("level").HasConversion<string>().HasMaxLength(16);
        notice.Property(value => value.Sent).HasColumnName("sent");
        notice.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        notice.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    // Los pasos de estado (tarjeta 804), append-only y fuera del agregado. CASCADE porque el purgador de un pod viejo no conoce la tabla y
    // borra los proyectos.
    private static void ConfigureStatusChange(ModelBuilder modelBuilder)
    {
        var change = modelBuilder.Entity<ProjectStatusChange>();
        change.ToTable("project_status_changes", Schema);
        change.HasKey(value => value.Id);
        change.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        change.Property(value => value.TenantId).HasColumnName("tenant_id");
        change.Property(value => value.ProjectId).HasColumnName("project_id");
        change.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        change.Property(value => value.ClosedOn).HasColumnName("closed_on").HasColumnType("date");
        change.Property(value => value.Reason)
            .HasColumnName("reason")
            .HasMaxLength(Math.Max(Project.ClosingNoteMaxLength, Project.CancelReasonMaxLength));
        change.Property(value => value.ActorMemberId).HasColumnName("actor_member_id");
        change.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        change.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
        change.HasIndex(value => new { value.ProjectId, value.OccurredAt }).HasDatabaseName("IX_project_status_changes_project");
    }

    // El hito de una fase opcional agregada (tarjeta 670), fuera del agregado. El índice único deja un hito por fase: dos altas a la vez las
    // separa la versión del proyecto y, si el INSERT llega antes que su UPDATE, este índice. CASCADE porque el purgador de un pod viejo no
    // conoce la tabla y borra los proyectos.
    private static void ConfigureAddedMilestone(ModelBuilder modelBuilder)
    {
        var milestone = modelBuilder.Entity<ProjectAddedMilestone>();
        milestone.ToTable("project_added_milestones", Schema);
        milestone.HasKey(value => value.Id);
        milestone.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        milestone.Property(value => value.TenantId).HasColumnName("tenant_id");
        milestone.Property(value => value.ProjectId).HasColumnName("project_id");
        milestone.Property(value => value.PhaseId).HasColumnName("phase_id");
        milestone.Property(value => value.Name).HasColumnName("name").HasMaxLength(ProjectAddedMilestone.NameMaxLength);
        milestone.Property(value => value.PaymentPlan).HasColumnName("payment_plan").HasConversion<string>().HasMaxLength(32);
        milestone.Property(value => value.Base).HasColumnName("base").HasColumnType("numeric(18,2)");
        milestone.Property(value => value.TaxableBase).HasColumnName("taxable_base").HasColumnType("numeric(18,2)");
        milestone.Property(value => value.ExemptBase).HasColumnName("exempt_base").HasColumnType("numeric(18,2)");
        milestone.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasColumnType("numeric(18,2)");
        milestone.Property(value => value.CreatedAt).HasColumnName("created_at");
        milestone.HasIndex(value => new { value.ProjectId, value.PhaseId }).IsUnique().HasDatabaseName(AddedMilestonePhaseIndex);
        milestone.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    // El corte atendido (tarjeta 653): una fila por proyecto. CASCADE porque el purgador de un pod viejo no conoce la tabla y borra los proyectos.
    private static void ConfigureBillingCutMark(ModelBuilder modelBuilder)
    {
        var mark = modelBuilder.Entity<ProjectBillingCutMark>();
        mark.ToTable("project_billing_cuts", Schema);
        mark.HasKey(value => value.ProjectId);
        mark.Property(value => value.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        mark.Property(value => value.TenantId).HasColumnName("tenant_id");
        mark.Property(value => value.HandledThrough).HasColumnName("handled_through").HasColumnType("date");
        mark.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        mark.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    // Los cierres ya avisados del plazo de soporte (tarjeta 806), fuera del agregado. closing_id no lleva FK a project_status_changes: al cerrar,
    // la marca se escribe antes de que SaveChangesAsync inserte esa fila. CASCADE porque el purgador de un pod viejo no conoce la tabla y borra
    // los proyectos.
    private static void ConfigureSupportNoticeMark(ModelBuilder modelBuilder)
    {
        var mark = modelBuilder.Entity<ProjectSupportNoticeMark>();
        mark.ToTable("project_support_notices", Schema);
        mark.HasKey(value => value.ClosingId);
        mark.Property(value => value.ClosingId).HasColumnName("closing_id").ValueGeneratedNever();
        mark.Property(value => value.TenantId).HasColumnName("tenant_id");
        mark.Property(value => value.ProjectId).HasColumnName("project_id");
        mark.Property(value => value.NotifiedAt).HasColumnName("notified_at");
        mark.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    // La ventana del aviso de cada cierre (tarjeta 848). CASCADE: el purgador de un pod viejo no conoce la tabla y borra los proyectos.
    private static void ConfigureSupportNoticeWindow(ModelBuilder modelBuilder)
    {
        var window = modelBuilder.Entity<ProjectSupportNoticeWindowRow>();
        window.ToTable("project_support_notice_windows", Schema);
        window.HasKey(value => value.ClosingId);
        window.Property(value => value.ClosingId).HasColumnName("closing_id").ValueGeneratedNever();
        window.Property(value => value.TenantId).HasColumnName("tenant_id");
        window.Property(value => value.ProjectId).HasColumnName("project_id");
        window.Property(value => value.NotifyFrom).HasColumnName("notify_from");
        window.Property(value => value.NotifyUntil).HasColumnName("notify_until");
        window.Property(value => value.RecordedAt).HasColumnName("recorded_at");
        window.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    // Los ajustes de cobro viven fuera del agregado Project (tarjeta 645), con su propia versión: guardar el equipo no choca con quien mueve
    // historias. La llave primaria es el proyecto: a lo sumo una fila por proyecto, y dos primeros guardados a la vez los separa la base. CASCADE
    // hasta projects porque el purgador de un pod viejo no conoce las tablas y borra los proyectos. El rol y la persona del equipo son referencias
    // blandas, sin FK: el purgador borra los roles primero (también el de un pod viejo) y los roles nunca se borran, sólo se archivan. La tarifa
    // no se guarda: la cotizada ya está congelada en su fuente y la de la configuración debe seguir a la configuración.
    private static void ConfigureBillingSettings(ModelBuilder modelBuilder)
    {
        var settings = modelBuilder.Entity<ProjectBillingSettings>();
        settings.ToTable("project_billing_settings", Schema, table =>
            table.HasCheckConstraint("CK_project_billing_settings_cut_day", "cut_day IS NULL OR cut_day BETWEEN 1 AND 28"));
        settings.HasKey(value => value.ProjectId).HasName(BillingSettingsPrimaryKey);
        settings.Property(value => value.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        settings.Property(value => value.TenantId).HasColumnName("tenant_id");
        settings.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        settings.Property(value => value.CreatedAt).HasColumnName("created_at");
        settings.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Tarjeta 650: el corte cambiado, la empresa que factura y su cuenta. billing_company_id es referencia blanda (CompanyReferenceLock).
        settings.Property(value => value.CutDay).HasColumnName("cut_day");
        settings.Property(value => value.CutDayChangedOn).HasColumnName("cut_day_changed_on").HasColumnType("date");
        settings.Property(value => value.CutBeforeChange).HasColumnName("cut_before_change").HasColumnType("date");
        settings.Property(value => value.PreviousCutBeforeChange).HasColumnName("previous_cut_before_change").HasColumnType("date");
        settings.Property(value => value.BillingCompanyId).HasColumnName("billing_company_id");
        settings.Property(value => value.BillingBankName).HasColumnName("billing_bank_name").HasMaxLength(ProjectBillingAccount.BankNameMaxLength);
        settings.Property(value => value.BillingAccountNumber)
            .HasColumnName("billing_account_number")
            .HasMaxLength(ProjectBillingAccount.AccountNumberMaxLength);
        settings.Property(value => value.BillingAccountCurrency).HasColumnName("billing_account_currency").HasMaxLength(3);
        settings.Ignore(value => value.BillingAccount);
        // Tarjeta 658. Con valor por defecto para las filas que ya existen y para el pod viejo, que inserta sin nombrar la columna.
        settings.Property(value => value.PreInvoiceEnabled)
            .HasColumnName("pre_invoice_enabled")
            .HasDefaultValue(false)
            .ValueGeneratedNever();
        // Tarjeta 664: igual que la anterior, apagada para las filas que ya existen y para el pod viejo.
        settings.Property(value => value.PurchaseOrderRequired)
            .HasColumnName("purchase_order_required")
            .HasDefaultValue(false)
            .ValueGeneratedNever();
        settings.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
        settings.HasMany(value => value.Team)
            .WithOne()
            .HasForeignKey(value => value.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
        settings.Navigation(value => value.Team).UsePropertyAccessMode(PropertyAccessMode.Field);

        var member = modelBuilder.Entity<ProjectTeamMember>();
        member.ToTable("project_team_members", Schema);
        member.HasKey(value => new { value.ProjectId, value.MemberId }).HasName(TeamMemberPrimaryKey);
        member.Property(value => value.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        member.Property(value => value.MemberId).HasColumnName("member_id").ValueGeneratedNever();
        member.Property(value => value.TenantId).HasColumnName("tenant_id");
        member.Property(value => value.RoleId).HasColumnName("role_id");
    }

    // La orden de compra del cliente (tarjeta 664). CASCADE porque el purgador de un pod viejo no conoce la tabla y borra los proyectos. Los
    // hitos y los cobros que tenía al anularla son uuid[] y no tablas: sólo se leen con su orden.
    private static void ConfigureClientPurchaseOrder(ModelBuilder modelBuilder)
    {
        var order = modelBuilder.Entity<ClientPurchaseOrder>();
        order.ToTable("client_purchase_orders", Schema);
        order.HasKey(value => value.Id);
        order.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        order.Property(value => value.TenantId).HasColumnName("tenant_id");
        order.Property(value => value.ProjectId).HasColumnName("project_id");
        order.Property(value => value.Number).HasColumnName("number").HasMaxLength(ClientPurchaseOrder.NumberMaxLength);
        order.Property(value => value.IssuedOn).HasColumnName("issued_on").HasColumnType("date");
        order.Property(value => value.Amount).HasColumnName("amount").HasPrecision(18, 2);
        order.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3);
        order.Property(value => value.Note).HasColumnName("note").HasMaxLength(ClientPurchaseOrder.NoteMaxLength);
        order.Property(value => value.FileId).HasColumnName("file_id");
        order.Property(value => value.FileName).HasColumnName("file_name").HasMaxLength(ClientPurchaseOrder.FileNameMaxLength);
        order.Ignore(value => value.MilestoneIds);
        order.Property<List<Guid>>("_milestoneIds")
            .HasField("_milestoneIds")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("milestone_ids")
            .HasColumnType("uuid[]");
        order.Property(value => value.VoidReason).HasColumnName("void_reason").HasMaxLength(ClientPurchaseOrder.VoidReasonMaxLength);
        order.Property(value => value.VoidedAt).HasColumnName("voided_at");
        order.Ignore(value => value.VoidedChargeIds);
        order.Property<List<Guid>>("_voidedChargeIds")
            .HasField("_voidedChargeIds")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("voided_charge_ids")
            .HasColumnType("uuid[]");
        order.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        order.Property(value => value.CreatedAt).HasColumnName("created_at");
        order.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        order.Ignore(value => value.IsInForce);
        order.HasOne<Project>().WithMany().HasForeignKey(value => value.ProjectId).OnDelete(DeleteBehavior.Cascade);
        order.HasIndex(value => new { value.TenantId, value.ProjectId }).HasDatabaseName("IX_client_purchase_orders_tenant_project");
        order.HasIndex(value => new { value.ProjectId, value.Number })
            .IsUnique()
            .HasFilter("voided_at IS NULL")
            .HasDatabaseName(ClientPurchaseOrderNumberIndex);
        order.HasIndex(value => value.FileId).HasDatabaseName("IX_client_purchase_orders_file");
    }

    private static void ConfigureChargeNumberCounter(ModelBuilder modelBuilder)
    {
        var counter = modelBuilder.Entity<ProjectChargeNumberCounter>();
        counter.ToTable("project_charge_number_counters", Schema);
        counter.HasKey(value => value.TenantId);
        counter.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        counter.Property(value => value.NextValue).HasColumnName("next_value").HasColumnType("bigint");
    }

    // La prefactura (tarjeta 658). status y responded_by por nombre y sin CHECK, como los demás enums del módulo. La cuenta son tres columnas,
    // entera o nada, como la de los ajustes.
    private static void ConfigurePreInvoice(ModelBuilder modelBuilder)
    {
        var preInvoice = modelBuilder.Entity<ProjectPreInvoice>();
        preInvoice.ToTable("project_pre_invoices", Schema);
        preInvoice.HasKey(value => value.Id);
        preInvoice.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        preInvoice.Property(value => value.TenantId).HasColumnName("tenant_id");
        preInvoice.Property(value => value.ChargeId).HasColumnName("charge_id");
        preInvoice.Property(value => value.Number).HasColumnName("number").HasColumnType("bigint");
        preInvoice.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
        preInvoice.Property(value => value.BankName).HasColumnName("bank_name").HasMaxLength(ProjectBillingAccount.BankNameMaxLength);
        preInvoice.Property(value => value.AccountNumber)
            .HasColumnName("account_number")
            .HasMaxLength(ProjectBillingAccount.AccountNumberMaxLength);
        preInvoice.Property(value => value.AccountCurrency).HasColumnName("account_currency").HasMaxLength(3);
        preInvoice.Property(value => value.SentAt).HasColumnName("sent_at");
        // Sin FK: la relación con el enlace sería circular, y sin página pública no hay fila a la que apuntar.
        preInvoice.Property(value => value.SendId).HasColumnName("send_id");
        preInvoice.Property(value => value.SendingSince).HasColumnName("sending_since");
        preInvoice.Property(value => value.RespondedAt).HasColumnName("responded_at");
        preInvoice.Property(value => value.RespondedBy).HasColumnName("responded_by").HasConversion<string>().HasMaxLength(16);
        preInvoice.Property(value => value.Comment).HasColumnName("comment").HasMaxLength(ProjectPreInvoice.CommentMaxLength);
        preInvoice.Property(value => value.VoidReason).HasColumnName("void_reason").HasMaxLength(ProjectCharge.ReasonMaxLength);
        preInvoice.Property(value => value.VoidedAt).HasColumnName("voided_at");
        preInvoice.Property(value => value.CreatedAt).HasColumnName("created_at");
        preInvoice.Ignore(value => value.BillingAccount);
        preInvoice.Ignore(value => value.IsOpen);
        preInvoice.Ignore(value => value.IsLive);
        preInvoice.HasIndex(value => new { value.TenantId, value.Number }).IsUnique().HasDatabaseName(PreInvoiceNumberIndex);
        // Con nombre los dos: EF guarda uno sólo por cada lista de columnas sin nombre.
        preInvoice.HasIndex(value => value.ChargeId, LivePreInvoiceIndex)
            .IsUnique()
            .HasFilter("status NOT IN ('ChangesRequested', 'Voided')")
            .HasDatabaseName(LivePreInvoiceIndex);
        preInvoice.HasIndex(value => value.ChargeId, "IX_project_pre_invoices_charge").HasDatabaseName("IX_project_pre_invoices_charge");
    }

    private static void ConfigurePreInvoiceLink(ModelBuilder modelBuilder)
    {
        var link = modelBuilder.Entity<ProjectPreInvoiceLink>();
        link.ToTable("project_pre_invoice_links", Schema);
        link.HasKey(value => value.Id);
        link.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        link.Property(value => value.TenantId).HasColumnName("tenant_id");
        link.Property(value => value.PreInvoiceId).HasColumnName("pre_invoice_id");
        link.Property(value => value.TokenHash).HasColumnName("token_hash");
        link.Property(value => value.CreatedAt).HasColumnName("created_at");
        link.HasOne<ProjectPreInvoice>()
            .WithMany()
            .HasForeignKey(value => value.PreInvoiceId)
            .OnDelete(DeleteBehavior.Cascade);
        link.HasIndex(value => value.TokenHash).IsUnique().HasDatabaseName("IX_project_pre_invoice_links_token_hash");
        link.HasIndex(value => value.PreInvoiceId).HasDatabaseName("IX_project_pre_invoice_links_pre_invoice");
    }

    private static void ConfigurePreInvoiceNumberCounter(ModelBuilder modelBuilder)
    {
        var counter = modelBuilder.Entity<ProjectPreInvoiceNumberCounter>();
        counter.ToTable("project_pre_invoice_number_counters", Schema);
        counter.HasKey(value => value.TenantId);
        counter.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        counter.Property(value => value.NextValue).HasColumnName("next_value").HasColumnType("bigint");
    }
}
