using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Las propuestas de reubicación y sus movimientos (spec 2026-12-07 §3.3). Cabecera y tabla hija: un movimiento sólo cambia su
/// <c>task_id</c> al aprobar y con <c>jsonb</c> habría que reescribir la lista entera. Mismo criterio que
/// <see cref="OperatingProfileModel"/>: enums como texto y la FK a bodega la crea la migración a mano (el agregado guarda
/// <see cref="Guid"/>). Los movimientos no tienen FK a ubicaciones, placas ni tareas: la propuesta es historia. Tampoco
/// <c>ai_request_id</c> la tiene hacia el registro de la IA.
/// </summary>
internal static class RelocationProposalModel
{
    private const string Schema = WmsDbContext.Schema;

    private const int EnumMaxLength = 16;

    public const string WarehouseIndex = "IX_relocation_proposals_warehouse";
    public const string OrdinalIndex = "IX_relocation_moves_ordinal";
    public const string ProposalForeignKey = "FK_relocation_moves_proposal";
    public const string WarehouseForeignKey = "FK_relocation_proposals_warehouse";

    // Web: camelCase. Leer tolera propiedades desconocidas y una regla que falte queda en false (el catálogo crece sin migración).
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Configure(ModelBuilder modelBuilder)
    {
        ConfigureProposal(modelBuilder);
        ConfigureMove(modelBuilder);
    }

    private static void ConfigureProposal(ModelBuilder modelBuilder)
    {
        var proposal = modelBuilder.Entity<RelocationProposal>();
        proposal.ToTable("relocation_proposals", Schema, table =>
        {
            table.HasCheckConstraint("CK_relocation_proposals_status", "status IN ('Draft','Approved','Discarded','Stale')");
            table.HasCheckConstraint("CK_relocation_proposals_origin", "origin IN ('Rules','AiAssisted')");
            table.HasCheckConstraint(
                "CK_relocation_proposals_ai",
                "(origin = 'Rules' AND ai_explanation IS NULL AND ai_request_id IS NULL) "
                + "OR (origin = 'AiAssisted' AND ai_explanation IS NOT NULL AND ai_request_id IS NOT NULL)");
            table.HasCheckConstraint("CK_relocation_proposals_objective", "objective IN ('LessTravel','Ergonomics','Balance')");
            table.HasCheckConstraint("CK_relocation_proposals_scope", "scope IN ('ClassA','ClassAB','All')");
            table.HasCheckConstraint("CK_relocation_proposals_max_moves", "max_moves BETWEEN 1 AND 200");
            table.HasCheckConstraint(
                "CK_relocation_proposals_resolved",
                "(status = 'Draft' AND resolved_at IS NULL AND resolved_by IS NULL) "
                + "OR (status IN ('Approved','Discarded') AND resolved_at IS NOT NULL AND resolved_by IS NOT NULL) "
                + "OR (status = 'Stale' AND resolved_at IS NOT NULL AND resolved_by IS NULL)");
        });
        proposal.HasKey(value => value.Id);
        proposal.Property(value => value.AiExplanation)
            .HasColumnName("ai_explanation")
            .HasColumnType("jsonb")
            .HasConversion(
                paragraphs => JsonSerializer.Serialize(paragraphs, JsonOptions),
                json => JsonSerializer.Deserialize<List<string>>(json, JsonOptions)!,
                ComparerOf<IReadOnlyList<string>?, List<string>>());
        proposal.Property(value => value.AiRequestId).HasColumnName("ai_request_id");
        proposal.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        proposal.Property(value => value.TenantId).HasColumnName("tenant_id");
        proposal.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        proposal.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(EnumMaxLength);
        proposal.Property(value => value.Origin).HasColumnName("origin").HasConversion<string>().HasMaxLength(EnumMaxLength);
        proposal.Property(value => value.Objective).HasColumnName("objective").HasConversion<string>().HasMaxLength(EnumMaxLength);
        proposal.Property(value => value.Scope).HasColumnName("scope").HasConversion<string>().HasMaxLength(EnumMaxLength);
        proposal.Property(value => value.MaxMoves).HasColumnName("max_moves");
        Jsonb(proposal.Property(value => value.Rules).HasColumnName("rules"));
        proposal.Property(value => value.BasedOnProfileVersion).HasColumnName("based_on_profile_version");
        proposal.Property(value => value.LayoutVersion).HasColumnName("layout_version");
        proposal.Property(value => value.WindowFrom).HasColumnName("window_from");
        proposal.Property(value => value.WindowTo).HasColumnName("window_to");
        proposal.Property(value => value.WindowDays).HasColumnName("window_days");
        proposal.Property(value => value.TravelOrigin).HasColumnName("travel_origin").HasMaxLength(EnumMaxLength);
        Jsonb(proposal.Property(value => value.Before).HasColumnName("before"));
        Jsonb(proposal.Property(value => value.After).HasColumnName("after"));
        proposal.Property(value => value.ValidCount).HasColumnName("valid_count");
        proposal.Property(value => value.CreatedBy).HasColumnName("created_by");
        proposal.Property(value => value.CreatedAt).HasColumnName("created_at");
        proposal.Property(value => value.ExpiresAt).HasColumnName("expires_at");
        proposal.Property(value => value.ResolvedBy).HasColumnName("resolved_by");
        proposal.Property(value => value.ResolvedAt).HasColumnName("resolved_at");
        proposal.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();

        // Todas las lecturas van por tenant y bodega.
        proposal.HasIndex(value => new { value.TenantId, value.WarehouseId, value.CreatedAt }, WarehouseIndex)
            .IsDescending(false, false, true);

        // El movimiento no conoce a su propuesta: la clave es sombra y el dominio no la ve.
        proposal.HasMany(value => value.Moves)
            .WithOne()
            .HasForeignKey("ProposalId")
            .HasConstraintName(ProposalForeignKey)
            .OnDelete(DeleteBehavior.Cascade);
        proposal.Navigation(value => value.Moves).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureMove(ModelBuilder modelBuilder)
    {
        var move = modelBuilder.Entity<RelocationMove>();
        move.ToTable("relocation_moves", Schema, table =>
            table.HasCheckConstraint("CK_relocation_moves_rejection", "valid = (rejection IS NULL)"));
        move.HasKey(value => value.Id);
        // El id lo pone el dominio.
        move.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        move.Property<Guid>("ProposalId").HasColumnName("proposal_id");
        move.Property(value => value.Ordinal).HasColumnName("ordinal");
        move.Property(value => value.OwnerId).HasColumnName("owner_id");
        move.Property(value => value.VariantId).HasColumnName("variant_id");
        move.Property(value => value.HandlingUnitId).HasColumnName("handling_unit_id");
        move.Property(value => value.FromLocationId).HasColumnName("from_location_id");
        move.Property(value => value.ToLocationId).HasColumnName("to_location_id");
        move.Property(value => value.AbcClass).HasColumnName("abc_class").HasMaxLength(1);
        move.Property(value => value.PickLines).HasColumnName("pick_lines");
        move.Property(value => value.Units).HasColumnName("units").HasPrecision(18, 6);
        move.Property(value => value.Lines)
            .HasColumnName("lines")
            .HasColumnType("jsonb")
            .HasConversion(
                lines => JsonSerializer.Serialize(lines, JsonOptions),
                json => JsonSerializer.Deserialize<List<RelocationMoveLine>>(json, JsonOptions)!,
                ComparerOf<IReadOnlyList<RelocationMoveLine>, List<RelocationMoveLine>>());
        move.Property(value => value.Valid).HasColumnName("valid");
        move.Property(value => value.Rejection).HasColumnName("rejection").HasMaxLength(40);
        move.Property(value => value.SavedMetersPerDay).HasColumnName("saved_meters_per_day").HasPrecision(12, 2);
        move.Property(value => value.TaskId).HasColumnName("task_id");

        move.HasIndex("ProposalId", nameof(RelocationMove.Ordinal)).IsUnique().HasDatabaseName(OrdinalIndex);
    }

    private static void Jsonb<T>(PropertyBuilder<T> property)
        where T : class =>
        property
            .HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, JsonOptions),
                json => JsonSerializer.Deserialize<T>(json, JsonOptions)!,
                ComparerOf<T, T>());

    // Los valores no cambian después de crearse, pero EF exige un comparador para un tipo de referencia convertido: por el JSON.
    private static ValueComparer<T> ComparerOf<T, TConcrete>()
        where TConcrete : class, T =>
        new(
            (left, right) => JsonSerializer.Serialize(left, JsonOptions) == JsonSerializer.Serialize(right, JsonOptions),
            value => JsonSerializer.Serialize(value, JsonOptions).GetHashCode(StringComparison.Ordinal),
            value => JsonSerializer.Deserialize<TConcrete>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!);
}
