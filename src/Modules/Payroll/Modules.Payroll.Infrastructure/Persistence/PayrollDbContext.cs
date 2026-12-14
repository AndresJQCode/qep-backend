using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Infrastructure.Persistence;

public sealed class PayrollDbContext(DbContextOptions<PayrollDbContext> options)
    : DbContext(options)
{
    public const string Schema = "payroll";

    private static readonly ValueConverter<CompanyPayrollSettingsId, Guid> SettingsIdConverter =
        new(id => id.Value, value => new CompanyPayrollSettingsId(value));

    private static readonly ValueConverter<VacationBalanceId, Guid> VacationBalanceIdConverter =
        new(id => id.Value, value => new VacationBalanceId(value));

    private static readonly ValueConverter<LeaveRequestId, Guid> LeaveRequestIdConverter =
        new(id => id.Value, value => new LeaveRequestId(value));

    private static readonly ValueConverter<PayrollConceptId, Guid> ConceptIdConverter =
        new(id => id.Value, value => new PayrollConceptId(value));

    private static readonly ValueConverter<PayrollPeriodId, Guid> PeriodIdConverter =
        new(id => id.Value, value => new PayrollPeriodId(value));

    private static readonly ValueConverter<PeriodEventId, Guid> PeriodEventIdConverter =
        new(id => id.Value, value => new PeriodEventId(value));

    private static readonly ValueConverter<RecurringConceptId, Guid> RecurringIdConverter =
        new(id => id.Value, value => new RecurringConceptId(value));

    private static readonly ValueConverter<AbsenceId, Guid> AbsenceIdConverter =
        new(id => id.Value, value => new AbsenceId(value));

    private static readonly ValueConverter<VacationId, Guid> VacationIdConverter =
        new(id => id.Value, value => new VacationId(value));

    // The typed months of an external vacation live as jsonb in the row: they are read and written whole, never queried.
    private static readonly ValueConverter<IReadOnlyList<ExternalVacationMonth>, string> ExternalMonthsConverter = new(
        months => JsonSerializer.Serialize(months, PayrollJson.Options),
        json => JsonSerializer.Deserialize<List<ExternalVacationMonth>>(json, PayrollJson.Options)!);

    private static readonly ValueComparer<IReadOnlyList<ExternalVacationMonth>> ExternalMonthsComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        months => months.Aggregate(0, (hash, month) => HashCode.Combine(hash, month)),
        months => months.ToList());

    public DbSet<CompanyPayrollSettings> CompanySettings => Set<CompanyPayrollSettings>();

    public DbSet<PayrollConcept> Concepts => Set<PayrollConcept>();

    public DbSet<PayrollPeriod> Periods => Set<PayrollPeriod>();

    public DbSet<PeriodInput> PeriodInputs => Set<PeriodInput>();

    public DbSet<PeriodEvent> PeriodEvents => Set<PeriodEvent>();

    public DbSet<PeriodNote> PeriodNotes => Set<PeriodNote>();

    public DbSet<RecurringConcept> RecurringConcepts => Set<RecurringConcept>();

    public DbSet<Vacation> Vacations => Set<Vacation>();

    public DbSet<Absence> Absences => Set<Absence>();

    public DbSet<VacationBalance> VacationBalances => Set<VacationBalance>();

    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();

    internal DbSet<EmployeeResultRow> EmployeeResults => Set<EmployeeResultRow>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    // Write projection of platform.outbox_messages (ExcludeFromMigrations): Tenancy owns the table.
    internal DbSet<PayrollOutboxMessage> Outbox => Set<PayrollOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureOutboxProjection(modelBuilder);
        ConfigureCompanySettings(modelBuilder);
        ConfigureConcept(modelBuilder);
        ConfigurePeriod(modelBuilder);
        ConfigurePeriodInput(modelBuilder);
        ConfigurePeriodEvent(modelBuilder);
        ConfigurePeriodNote(modelBuilder);
        ConfigureEmployeeResult(modelBuilder);
        ConfigureRecurringConcept(modelBuilder);
        ConfigureVacation(modelBuilder);
        ConfigureAbsence(modelBuilder);
        ConfigureVacationBalance(modelBuilder);
        ConfigureLeaveRequest(modelBuilder);
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<PayrollOutboxMessage>();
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

    // `column IN ('A','B')` para un enum guardado como texto: la base no depende de quien escribe.
    private static string In<TEnum>(string column)
        where TEnum : struct, Enum =>
        $"{column} IN ({string.Join(',', Enum.GetNames<TEnum>().Select(name => $"'{name}'"))})";

    private static void ConfigureCompanySettings(ModelBuilder modelBuilder)
    {
        var settings = modelBuilder.Entity<CompanyPayrollSettings>();
        settings.ToTable("company_settings", Schema, table =>
        {
            table.HasCheckConstraint("CK_company_settings_transport_frequency", In<TransportFrequency>("transport_frequency"));
            table.HasCheckConstraint("CK_company_settings_transport_cap_base", In<TransportCapBase>("transport_cap_base"));
            table.HasCheckConstraint("CK_company_settings_overtime_base", In<OvertimeBase>("overtime_base"));
            table.HasCheckConstraint(
                "CK_company_settings_general_illness_top_up", In<GeneralIllnessTopUp>("general_illness_top_up"));
        });
        settings.HasKey(value => value.Id);
        settings.Property(value => value.Id).HasColumnName("id").HasConversion(SettingsIdConverter).ValueGeneratedNever();
        settings.Property(value => value.TenantId).HasColumnName("tenant_id");
        // FK real a companies.companies, agregada a mano en la migración (R-19): EF no modela relaciones entre DbContext de módulos.
        settings.Property(value => value.CompanyId).HasColumnName("company_id");
        settings.Property(value => value.TransportFrequency).HasColumnName("transport_frequency").HasConversion<string>().HasMaxLength(32);
        settings.Property(value => value.TransportCapBase).HasColumnName("transport_cap_base").HasConversion<string>().HasMaxLength(32);
        settings.Property(value => value.OvertimeBase).HasColumnName("overtime_base").HasConversion<string>().HasMaxLength(32);
        settings.Property(value => value.Exonerated).HasColumnName("exonerated");
        settings.Property(value => value.DualControl).HasColumnName("dual_control");
        // Additive (expand/contract): a pod from the previous version does not name the column and the default fills it.
        settings.Property(value => value.GeneralIllnessTopUp).HasColumnName("general_illness_top_up").HasConversion<string>()
            .HasMaxLength(32).HasDefaultValue(GeneralIllnessTopUp.None);
        settings.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        settings.Property(value => value.CreatedAt).HasColumnName("created_at");
        settings.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        settings.HasIndex(value => new { value.TenantId, value.CompanyId })
            .IsUnique()
            .HasDatabaseName("IX_company_settings_tenant_company");
    }

    private static void ConfigureVacationBalance(ModelBuilder modelBuilder)
    {
        var balance = modelBuilder.Entity<VacationBalance>();
        balance.ToTable("vacation_balances", Schema, table =>
            table.HasCheckConstraint(
                "CK_vacation_balances_initial_days",
                FormattableString.Invariant(
                    $"initial_days >= 0 AND initial_days <= {VacationBalance.MaxInitialDays}")));
        balance.HasKey(value => value.Id);
        balance.Property(value => value.Id).HasColumnName("id").HasConversion(VacationBalanceIdConverter).ValueGeneratedNever();
        balance.Property(value => value.TenantId).HasColumnName("tenant_id");
        // FK real a companies.companies, agregada a mano en la migración (R-19): EF no modela relaciones entre DbContext de módulos.
        balance.Property(value => value.CompanyId).HasColumnName("company_id");
        balance.Property(value => value.EmployeeId).HasColumnName("employee_id");
        balance.Property(value => value.InitialDays).HasColumnName("initial_days").HasColumnType("numeric(5,2)");
        balance.Property(value => value.AsOfDate).HasColumnName("as_of_date");
        balance.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        balance.Property(value => value.CreatedAt).HasColumnName("created_at");
        balance.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        balance.HasIndex(value => new { value.TenantId, value.CompanyId, value.EmployeeId })
            .IsUnique()
            .HasDatabaseName("IX_vacation_balances_tenant_company_employee");
    }

    private static void ConfigureLeaveRequest(ModelBuilder modelBuilder)
    {
        var request = modelBuilder.Entity<LeaveRequest>();
        request.ToTable("leave_requests", Schema, table =>
        {
            table.HasCheckConstraint("CK_leave_requests_type", In<LeaveRequestType>("type"));
            table.HasCheckConstraint("CK_leave_requests_status", In<LeaveRequestStatus>("status"));
            table.HasCheckConstraint("CK_leave_requests_dates", "end_date >= start_date");
            // A compensated vacation takes no days (CST art. 189): it has its compensated days instead.
            table.HasCheckConstraint("CK_leave_requests_days", "days >= 1 OR type = 'CompensatedVacation'");
            table.HasCheckConstraint(
                "CK_leave_requests_rejection_reason", "rejection_reason IS NULL OR status = 'Rejected'");
            table.HasCheckConstraint("CK_leave_requests_vacation", "vacation_id IS NULL OR status = 'Approved'");
            table.HasCheckConstraint(
                "CK_leave_requests_rejected_reason", "status <> 'Rejected' OR rejection_reason IS NOT NULL");
            table.HasCheckConstraint(
                "CK_leave_requests_reviewed", "(status IN ('Pending','Cancelled')) = (reviewed_at IS NULL)");
            table.HasCheckConstraint(
                "CK_leave_requests_annulled", "(status = 'Annulled') = (annulled_at IS NOT NULL)");
            table.HasCheckConstraint("CK_leave_requests_absence", "absence_id IS NULL OR status = 'Approved'");
            table.HasCheckConstraint(
                "CK_leave_requests_attachment", "(attachment_file_id IS NULL) = (attachment_file_name IS NULL)");
            table.HasCheckConstraint(
                "CK_leave_requests_attachment_type",
                "attachment_file_id IS NULL OR type NOT IN ('Vacation','CompensatedVacation')");
            table.HasCheckConstraint(
                "CK_leave_requests_attachment_required",
                "type NOT IN ('GeneralIllness','WorkAccident','Maternity','Paternity') OR attachment_file_id IS NOT NULL");
            table.HasCheckConstraint(
                "CK_leave_requests_extension", "NOT is_extension OR type IN ('GeneralIllness','WorkAccident')");
            table.HasCheckConstraint(
                "CK_leave_requests_compensated",
                "(type = 'CompensatedVacation' AND compensated_days IS NOT NULL AND days = 0 AND start_date = end_date)"
                + " OR (type <> 'CompensatedVacation' AND compensated_days IS NULL)");
        });
        request.HasKey(value => value.Id);
        request.Property(value => value.Id).HasColumnName("id").HasConversion(LeaveRequestIdConverter).ValueGeneratedNever();
        request.Property(value => value.TenantId).HasColumnName("tenant_id");
        // FK real a companies.companies, agregada a mano en la migración (R-19): EF no modela relaciones entre DbContext de módulos.
        request.Property(value => value.CompanyId).HasColumnName("company_id");
        request.Property(value => value.EmployeeId).HasColumnName("employee_id");
        request.Property(value => value.Type).HasColumnName("type").HasConversion<string>().HasMaxLength(32);
        request.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
        request.Property(value => value.StartDate).HasColumnName("start_date");
        request.Property(value => value.EndDate).HasColumnName("end_date");
        request.Property(value => value.Days).HasColumnName("days");
        // Additive (expand/contract): nullable, a pod from the previous version does not name it.
        request.Property(value => value.CompensatedDays).HasColumnName("compensated_days").HasPrecision(5, 2);
        request.Property(value => value.Notes).HasColumnName("notes").HasMaxLength(LeaveRequest.MaxNotesLength);
        request.Property(value => value.RejectionReason).HasColumnName("rejection_reason").HasMaxLength(500);
        request.Property(value => value.ExceedsBalance).HasColumnName("exceeds_balance");
        // Additive (expand/contract): the review columns are nullable, a pod from the previous version does not name them.
        request.Property(value => value.VacationId).HasColumnName("vacation_id").HasConversion(VacationIdConverter);
        request.Property(value => value.ReviewedBy).HasColumnName("reviewed_by");
        request.Property(value => value.ReviewedByName).HasColumnName("reviewed_by_name").HasMaxLength(200);
        request.Property(value => value.ReviewedAt).HasColumnName("reviewed_at");
        request.Property(value => value.AnnulledBy).HasColumnName("annulled_by");
        request.Property(value => value.AnnulledByName).HasColumnName("annulled_by_name").HasMaxLength(200);
        request.Property(value => value.AnnulledAt).HasColumnName("annulled_at");
        request.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        request.Property(value => value.CreatedAt).HasColumnName("created_at");
        request.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Additive (expand/contract): a pod from the previous version does not name these columns and the default fills is_extension.
        request.Property(value => value.IsExtension).HasColumnName("is_extension").HasDefaultValue(false);
        request.Property(value => value.AttachmentFileId).HasColumnName("attachment_file_id");
        request.Property(value => value.AttachmentFileName).HasColumnName("attachment_file_name")
            .HasMaxLength(LeaveRequest.MaxAttachmentFileNameLength);
        // No FK to storage.file_resources (another module): the sweep and the tenant purger keep it consistent.
        request.Property(value => value.AbsenceId).HasColumnName("absence_id").HasConversion(AbsenceIdConverter);
        // SET NULL: HR can still delete the absence through its own route, the request is left without the link.
        request.HasOne<Absence>().WithMany().HasForeignKey(value => value.AbsenceId).OnDelete(DeleteBehavior.SetNull);
        request.HasIndex(value => value.AbsenceId)
            .IsUnique()
            .HasDatabaseName("IX_leave_requests_absence_id");
        // SET NULL: HR can still delete that vacation through its own route, the request is left without the link.
        request.HasOne<Vacation>().WithMany().HasForeignKey(value => value.VacationId).OnDelete(DeleteBehavior.SetNull);
        request.HasIndex(value => value.VacationId)
            .IsUnique()
            .HasDatabaseName("IX_leave_requests_vacation_id");
        request.HasIndex(value => new { value.TenantId, value.Status, value.CreatedAt })
            .HasDatabaseName("IX_leave_requests_tenant_status_created");
        request.HasIndex(value => new { value.TenantId, value.EmployeeId, value.StartDate })
            .HasDatabaseName("IX_leave_requests_tenant_employee_start");
    }

    private static void ConfigureConcept(ModelBuilder modelBuilder)
    {
        var concept = modelBuilder.Entity<PayrollConcept>();
        concept.ToTable("concepts", Schema, table =>
            table.HasCheckConstraint("CK_concepts_kind", In<ConceptKind>("kind")));
        concept.HasKey(value => value.Id);
        concept.Property(value => value.Id).HasColumnName("id").HasConversion(ConceptIdConverter).ValueGeneratedNever();
        concept.Property(value => value.TenantId).HasColumnName("tenant_id");
        concept.Property(value => value.CompanyId).HasColumnName("company_id");
        concept.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(32);
        concept.Property(value => value.Name).HasColumnName("name").HasMaxLength(80);
        concept.Property(value => value.NormalizedName).HasColumnName("normalized_name").HasMaxLength(80);
        concept.Property(value => value.DefaultSalaryConstitutive).HasColumnName("default_salary_constitutive");
        // Additive (expand/contract), and no CHECK on purpose: a pod from the previous version changes default_salary_constitutive
        // without knowing this column, and a constraint would turn that into a 500. The catalog reads SuggestsOccasional.
        concept.Property(value => value.DefaultOccasional).HasColumnName("default_occasional").HasDefaultValue(false);
        concept.Ignore(value => value.SuggestsOccasional);
        concept.Property(value => value.Multiplier).HasColumnName("multiplier").HasPrecision(18, 6);
        concept.Property(value => value.ArchivedAt).HasColumnName("archived_at");
        concept.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        concept.Property(value => value.CreatedAt).HasColumnName("created_at");
        concept.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        concept.Ignore(value => value.Archived);
        // El nombre es único por empresa y tipo, archivados incluidos.
        concept.HasIndex(value => new { value.TenantId, value.CompanyId, value.Kind, value.NormalizedName })
            .IsUnique()
            .HasDatabaseName("IX_concepts_tenant_company_kind_normalized_name");
    }

    private static void ConfigurePeriod(ModelBuilder modelBuilder)
    {
        var period = modelBuilder.Entity<PayrollPeriod>();
        period.ToTable("periods", Schema, table =>
        {
            table.HasCheckConstraint("CK_periods_half", In<PayrollHalf>("half"));
            table.HasCheckConstraint("CK_periods_status", In<PayrollPeriodStatus>("status"));
        });
        period.HasKey(value => value.Id);
        period.Property(value => value.Id).HasColumnName("id").HasConversion(PeriodIdConverter).ValueGeneratedNever();
        period.Property(value => value.TenantId).HasColumnName("tenant_id");
        // FK real a companies.companies, agregada a mano en la migración (R-19).
        period.Property(value => value.CompanyId).HasColumnName("company_id");
        period.Property(value => value.StartDate).HasColumnName("start_date");
        period.Property(value => value.EndDate).HasColumnName("end_date");
        period.Property(value => value.Half).HasColumnName("half").HasConversion<string>().HasMaxLength(32);
        period.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
        period.Property(value => value.Outdated).HasColumnName("outdated");
        period.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        period.Property(value => value.LegalValuesJson).HasColumnName("legal_values").HasColumnType("jsonb");
        period.Property(value => value.LegalValuesDate).HasColumnName("legal_values_date");
        period.Property(value => value.EngineVersion).HasColumnName("engine_version").HasMaxLength(32);
        period.Property(value => value.Fingerprint).HasColumnName("fingerprint").HasMaxLength(128);
        period.Property(value => value.ExcludedJson).HasColumnName("excluded").HasColumnType("jsonb");
        period.Property(value => value.LastLiquidatedBy).HasColumnName("last_liquidated_by");
        period.Property(value => value.LastLiquidatedByName).HasColumnName("last_liquidated_by_name").HasMaxLength(200);
        period.Property(value => value.LastLiquidatedAt).HasColumnName("last_liquidated_at");
        period.Property(value => value.ApprovedBy).HasColumnName("approved_by");
        period.Property(value => value.ApprovedByName).HasColumnName("approved_by_name").HasMaxLength(200);
        period.Property(value => value.ApprovedAt).HasColumnName("approved_at");
        period.Property(value => value.ClosedBy).HasColumnName("closed_by");
        period.Property(value => value.ClosedByName).HasColumnName("closed_by_name").HasMaxLength(200);
        period.Property(value => value.ClosedAt).HasColumnName("closed_at");
        period.Property(value => value.CreatedAt).HasColumnName("created_at");
        period.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        period.HasMany(value => value.Inputs).WithOne().HasForeignKey(input => input.PeriodId).OnDelete(DeleteBehavior.Cascade);
        period.HasMany(value => value.Events).WithOne().HasForeignKey(evt => evt.PeriodId).OnDelete(DeleteBehavior.Cascade);
        period.HasMany(value => value.Notes).WithOne().HasForeignKey(note => note.PeriodId).OnDelete(DeleteBehavior.Cascade);
        period.Navigation(value => value.Notes).UsePropertyAccessMode(PropertyAccessMode.Field);
        period.Navigation(value => value.Inputs).UsePropertyAccessMode(PropertyAccessMode.Field);
        period.Navigation(value => value.Events).UsePropertyAccessMode(PropertyAccessMode.Field);
        // Una quincena por empresa: abrir dos veces la misma es la carrera de ensure-current (R-13).
        period.HasIndex(value => new { value.TenantId, value.CompanyId, value.StartDate })
            .IsUnique()
            .HasDatabaseName("IX_periods_tenant_company_start");
    }

    private static void ConfigurePeriodInput(ModelBuilder modelBuilder)
    {
        var input = modelBuilder.Entity<PeriodInput>();
        input.ToTable("period_inputs", Schema, table =>
        {
            table.HasCheckConstraint("CK_period_inputs_kind", In<ConceptKind>("kind"));
            table.HasCheckConstraint(
                "CK_period_inputs_marks",
                "(kind = 'Income' OR (NOT occasional AND NOT already_paid)) AND (NOT occasional OR salary_constitutive IS FALSE)");
        });
        input.HasKey(value => value.Id);
        input.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        input.Property(value => value.PeriodId).HasColumnName("period_id").HasConversion(PeriodIdConverter);
        input.Property(value => value.EmployeeId).HasColumnName("employee_id");
        input.Property(value => value.ConceptId).HasColumnName("concept_id");
        input.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(32);
        input.Property(value => value.Hours).HasColumnName("hours").HasPrecision(6, 2);
        input.Property(value => value.Amount).HasColumnName("amount").HasPrecision(18, 2);
        input.Property(value => value.SalaryConstitutive).HasColumnName("salary_constitutive");
        // Additive (expand/contract): a pod from the previous version does not name these columns and inserts their defaults.
        input.Property(value => value.Occasional).HasColumnName("occasional").HasDefaultValue(false);
        input.Property(value => value.AlreadyPaid).HasColumnName("already_paid").HasDefaultValue(false);
        input.Property(value => value.Position).HasColumnName("position");
        input.HasIndex(value => new { value.PeriodId, value.EmployeeId }).HasDatabaseName("IX_period_inputs_period_employee");
    }

    // La nota por empleado y quincena (spec 2026-12-03): una fila por (período, empleado), dentro del agregado. El tenant sale del
    // período, como en period_inputs. Texto libre que puede traer datos de salud: no se copia a ninguna otra tabla.
    private static void ConfigurePeriodNote(ModelBuilder modelBuilder)
    {
        var note = modelBuilder.Entity<PeriodNote>();
        note.ToTable("period_notes", Schema);
        note.HasKey(value => new { value.PeriodId, value.EmployeeId });
        note.Property(value => value.PeriodId).HasColumnName("period_id").HasConversion(PeriodIdConverter);
        note.Property(value => value.EmployeeId).HasColumnName("employee_id");
        note.Property(value => value.Text).HasColumnName("text").HasMaxLength(500).IsRequired();
    }

    private static void ConfigurePeriodEvent(ModelBuilder modelBuilder)
    {
        var evt = modelBuilder.Entity<PeriodEvent>();
        evt.ToTable("period_events", Schema, table =>
        {
            table.HasCheckConstraint("CK_period_events_action", In<PeriodAction>("action"));
            table.HasCheckConstraint("CK_period_events_from_status", "from_status IS NULL OR " + In<PayrollPeriodStatus>("from_status"));
            table.HasCheckConstraint("CK_period_events_to_status", "to_status IS NULL OR " + In<PayrollPeriodStatus>("to_status"));
        });
        evt.HasKey(value => value.Id);
        evt.Property(value => value.Id).HasColumnName("id").HasConversion(PeriodEventIdConverter).ValueGeneratedNever();
        evt.Property(value => value.PeriodId).HasColumnName("period_id").HasConversion(PeriodIdConverter);
        evt.Property(value => value.Sequence).HasColumnName("sequence");
        evt.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        evt.Property(value => value.ActorSubjectId).HasColumnName("actor_subject_id");
        evt.Property(value => value.ActorName).HasColumnName("actor_name").HasMaxLength(200);
        evt.Property(value => value.Action).HasColumnName("action").HasConversion<string>().HasMaxLength(32);
        evt.Property(value => value.FromStatus).HasColumnName("from_status").HasConversion<string>().HasMaxLength(32);
        evt.Property(value => value.ToStatus).HasColumnName("to_status").HasConversion<string>().HasMaxLength(32);
        evt.Property(value => value.Reason).HasColumnName("reason").HasMaxLength(500);
        evt.Property(value => value.AbsencesConfirmed).HasColumnName("absences_confirmed");
        evt.HasIndex(value => new { value.PeriodId, value.OccurredAt, value.Sequence }).HasDatabaseName("IX_period_events_period_occurred");
    }

    private static void ConfigureEmployeeResult(ModelBuilder modelBuilder)
    {
        var result = modelBuilder.Entity<EmployeeResultRow>();
        result.ToTable("employee_results", Schema);
        result.HasKey(value => value.Id);
        result.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        result.Property(value => value.PeriodId).HasColumnName("period_id").HasConversion(PeriodIdConverter);
        result.Property(value => value.EmployeeId).HasColumnName("employee_id");
        result.Property(value => value.DocumentType).HasColumnName("document_type").HasMaxLength(32);
        result.Property(value => value.DocumentNumber).HasColumnName("document_number").HasMaxLength(30);
        result.Property(value => value.FullName).HasColumnName("full_name").HasMaxLength(250);
        result.Property(value => value.Position).HasColumnName("position").HasMaxLength(100);
        result.Property(value => value.Workplace).HasColumnName("workplace").HasMaxLength(250);
        result.Property(value => value.WorkedDays).HasColumnName("worked_days");
        result.Property(value => value.NegativeNet).HasColumnName("negative_net");
        result.Property(value => value.FinalSettlementPending).HasColumnName("final_settlement_pending");
        result.Property(value => value.EngineVersion).HasColumnName("engine_version").HasMaxLength(32);
        result.Property(value => value.Fingerprint).HasColumnName("fingerprint").HasMaxLength(128);
        result.Property(value => value.LinesJson).HasColumnName("lines").HasColumnType("jsonb");
        result.Property(value => value.SummaryJson).HasColumnName("summary").HasColumnType("jsonb");
        result.Property(value => value.MonthJson).HasColumnName("month").HasColumnType("jsonb");
        result.Property(value => value.RecurringAppliedJson).HasColumnName("recurring_applied").HasColumnType("jsonb");
        // Additive (expand/contract): a row written before vacations or absences existed reads 0 days and no photo.
        result.Property(value => value.VacationDays).HasColumnName("vacation_days").HasDefaultValue(0);
        result.Property(value => value.AbsenceDays).HasColumnName("absence_days").HasDefaultValue(0);
        result.Property(value => value.VacationPhotosJson).HasColumnName("vacation_photos").HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
        result.HasOne<PayrollPeriod>().WithMany().HasForeignKey(value => value.PeriodId).OnDelete(DeleteBehavior.Cascade);
        result.HasIndex(value => new { value.PeriodId, value.EmployeeId })
            .IsUnique()
            .HasDatabaseName("IX_employee_results_period_employee");
    }

    private static void ConfigureRecurringConcept(ModelBuilder modelBuilder)
    {
        var recurring = modelBuilder.Entity<RecurringConcept>();
        recurring.ToTable("recurring_concepts", Schema, table =>
        {
            table.HasCheckConstraint("CK_recurring_concepts_mode", In<RecurringMode>("mode"));
            table.HasCheckConstraint("CK_recurring_concepts_frequency", In<RecurringFrequency>("frequency"));
        });
        recurring.HasKey(value => value.Id);
        recurring.Property(value => value.Id).HasColumnName("id").HasConversion(RecurringIdConverter).ValueGeneratedNever();
        recurring.Property(value => value.TenantId).HasColumnName("tenant_id");
        recurring.Property(value => value.CompanyId).HasColumnName("company_id");
        recurring.Property(value => value.EmployeeId).HasColumnName("employee_id");
        recurring.Property(value => value.ConceptId).HasColumnName("concept_id");
        recurring.Property(value => value.Mode).HasColumnName("mode").HasConversion<string>().HasMaxLength(32);
        recurring.Property(value => value.Amount).HasColumnName("amount").HasPrecision(18, 2);
        recurring.Property(value => value.SalaryConstitutive).HasColumnName("salary_constitutive");
        recurring.Property(value => value.Cap).HasColumnName("cap").HasPrecision(18, 2);
        // Additive (expand/contract): a pod from the previous version does not name this column and inserts its default.
        recurring.Property(value => value.Frequency).HasColumnName("frequency").HasConversion<string>().HasMaxLength(32)
            .HasDefaultValue(RecurringFrequency.EveryHalf);
        recurring.Property(value => value.Active).HasColumnName("active");
        recurring.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        recurring.Property(value => value.CreatedAt).HasColumnName("created_at");
        recurring.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        recurring.HasIndex(value => new { value.TenantId, value.CompanyId, value.EmployeeId })
            .HasDatabaseName("IX_recurring_concepts_tenant_company_employee");
    }

    private static void ConfigureVacation(ModelBuilder modelBuilder)
    {
        var vacation = modelBuilder.Entity<Vacation>();
        vacation.ToTable("vacations", Schema, table =>
        {
            table.HasCheckConstraint("CK_vacations_origin", In<VacationOrigin>("origin"));
            table.HasCheckConstraint("CK_vacations_kind", In<VacationKind>("kind"));
            // A compensated vacation is a payment (spec 2026-12-03): one day, QEP, with its days; an enjoyed one has no days.
            table.HasCheckConstraint(
                "CK_vacations_compensated",
                "(kind = 'Compensated' AND compensated_days IS NOT NULL AND start_date = end_date AND origin = 'Qep')"
                + " OR (kind = 'Enjoyed' AND compensated_days IS NULL)");
        });
        vacation.HasKey(value => value.Id);
        vacation.Property(value => value.Id).HasColumnName("id").HasConversion(VacationIdConverter).ValueGeneratedNever();
        vacation.Property(value => value.TenantId).HasColumnName("tenant_id");
        // FK real a companies.companies, agregada a mano en la migración (R-19).
        vacation.Property(value => value.CompanyId).HasColumnName("company_id");
        vacation.Property(value => value.EmployeeId).HasColumnName("employee_id");
        vacation.Property(value => value.Origin).HasColumnName("origin").HasConversion<string>().HasMaxLength(16);
        vacation.Property(value => value.StartDate).HasColumnName("start_date");
        vacation.Property(value => value.EndDate).HasColumnName("end_date");
        vacation.Property(value => value.BusinessDays).HasColumnName("business_days");
        vacation.Property(value => value.ReturnDate).HasColumnName("return_date");
        vacation.Property(value => value.PreviousMonthIbc).HasColumnName("previous_month_ibc").HasPrecision(18, 2);
        vacation.Property(value => value.ExternalMonths).HasColumnName("external_months").HasColumnType("jsonb")
            .HasConversion(ExternalMonthsConverter, ExternalMonthsComparer).HasDefaultValueSql("'[]'::jsonb");
        // Additive (expand/contract): a pod from the previous version does not name these columns and inserts an enjoyed vacation.
        vacation.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16)
            .HasDefaultValue(VacationKind.Enjoyed);
        vacation.Property(value => value.CompensatedDays).HasColumnName("compensated_days").HasPrecision(5, 2);
        vacation.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        vacation.Property(value => value.CreatedAt).HasColumnName("created_at");
        vacation.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        vacation.HasIndex(value => new { value.TenantId, value.CompanyId, value.EmployeeId, value.StartDate })
            .HasDatabaseName("IX_vacations_tenant_company_employee_start");
        // The EXCLUDE constraint EX_vacations_no_overlap (no two enjoyed vacations of an employee share a day) is added by hand in
        // the migrations: EF does not model it. Since AddVacationKind it only looks at kind = 'Enjoyed'.
    }

    private static void ConfigureAbsence(ModelBuilder modelBuilder)
    {
        var absence = modelBuilder.Entity<Absence>();
        absence.ToTable("absences", Schema, table =>
        {
            table.HasCheckConstraint("CK_absences_type", In<AbsenceType>("type"));
            table.HasCheckConstraint("CK_absences_dates", "end_date >= start_date");
            table.HasCheckConstraint("CK_absences_top_up_choice", In<GeneralIllnessTopUpChoice>("top_up_choice"));
        });
        absence.HasKey(value => value.Id);
        absence.Property(value => value.Id).HasColumnName("id").HasConversion(AbsenceIdConverter).ValueGeneratedNever();
        absence.Property(value => value.TenantId).HasColumnName("tenant_id");
        // Real FK to companies.companies, added by hand in the migration (R-19).
        absence.Property(value => value.CompanyId).HasColumnName("company_id");
        absence.Property(value => value.EmployeeId).HasColumnName("employee_id");
        absence.Property(value => value.Type).HasColumnName("type").HasConversion<string>().HasMaxLength(32);
        absence.Property(value => value.StartDate).HasColumnName("start_date");
        absence.Property(value => value.EndDate).HasColumnName("end_date");
        absence.Property(value => value.ExtensionOf).HasColumnName("extension_of").HasConversion(AbsenceIdConverter);
        absence.Property(value => value.PreviousMonthIbc).HasColumnName("previous_month_ibc").HasPrecision(18, 2);
        absence.Property(value => value.Notes).HasColumnName("notes").HasMaxLength(500);
        // Additive (expand/contract): a pod from the previous version does not name the columns and the default fills them.
        absence.Property(value => value.TopUpChoice).HasColumnName("top_up_choice").HasConversion<string>().HasMaxLength(32)
            .HasDefaultValue(GeneralIllnessTopUpChoice.CompanyPolicy);
        absence.Property(value => value.TopUpReason).HasColumnName("top_up_reason").HasMaxLength(Absence.MaxTopUpReasonLength);
        absence.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        absence.Property(value => value.CreatedAt).HasColumnName("created_at");
        absence.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        absence.Ignore(value => value.Days);
        absence.HasIndex(value => new { value.TenantId, value.CompanyId, value.EmployeeId, value.StartDate })
            .HasDatabaseName("IX_absences_tenant_company_employee_start");
        // One extension per absence: two cannot extend the same one.
        absence.HasIndex(value => value.ExtensionOf).IsUnique().HasFilter("extension_of IS NOT NULL")
            .HasDatabaseName("UX_absences_extension_of");
        // A link with an extension cannot be deleted: RESTRICT. EX_absences_no_overlap (EXCLUDE) is added by hand in the migration.
        absence.HasOne<Absence>().WithMany().HasForeignKey(value => value.ExtensionOf).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_absences_absences_extension_of");
    }
}
