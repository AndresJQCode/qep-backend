using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.UnitTests;

/// <summary>El mapeo de las propuestas de reubicación (spec 2026-12-07 §3.3 y §7.1), sin abrir una base. Va en su archivo y no en
/// <c>WmsDbContextMappingTests</c> para no chocar con la rama que se trabaja en paralelo.</summary>
public sealed class RelocationMappingTests
{
    private static IModel Model()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);

        return context.GetService<IDesignTimeModel>().Model;
    }

    private static string Column(IEntityType entity, string property)
    {
        var mapped = entity.FindProperty(property)!;
        return $"{mapped.GetColumnName()}:{mapped.GetColumnType()}:{(mapped.IsNullable ? "null" : "not null")}";
    }

    [Fact]
    public void TheProposalIsMappedWithTextEnumsJsonbAndItsChecks()
    {
        var proposal = Model().FindEntityType(typeof(RelocationProposal))!;

        Assert.Equal(("relocation_proposals", "wms"), (proposal.GetTableName(), proposal.GetSchema()));
        Assert.Equal(
            [
                "status:character varying(16):not null",
                "origin:character varying(16):not null",
                "objective:character varying(16):not null",
                "scope:character varying(16):not null",
                "travel_origin:character varying(16):not null",
                "rules:jsonb:not null",
                "before:jsonb:not null",
                "after:jsonb:not null",
                "layout_version:bigint:not null",
                "resolved_by:uuid:null",
                "resolved_at:timestamp with time zone:null",
            ],
            new[]
            {
                nameof(RelocationProposal.Status), nameof(RelocationProposal.Origin), nameof(RelocationProposal.Objective),
                nameof(RelocationProposal.Scope), nameof(RelocationProposal.TravelOrigin), nameof(RelocationProposal.Rules),
                nameof(RelocationProposal.Before), nameof(RelocationProposal.After), nameof(RelocationProposal.LayoutVersion),
                nameof(RelocationProposal.ResolvedBy), nameof(RelocationProposal.ResolvedAt),
            }.Select(name => Column(proposal, name)).ToArray());
        Assert.True(proposal.FindProperty(nameof(RelocationProposal.Version))!.IsConcurrencyToken);
        Assert.Equal(
            [
                "CK_relocation_proposals_ai",
                "CK_relocation_proposals_max_moves",
                "CK_relocation_proposals_objective",
                "CK_relocation_proposals_origin",
                "CK_relocation_proposals_resolved",
                "CK_relocation_proposals_scope",
                "CK_relocation_proposals_status",
            ],
            proposal.GetCheckConstraints().Select(check => check.Name!).Order(StringComparer.Ordinal).ToArray());
        var index = Assert.Single(proposal.GetIndexes());
        Assert.Equal("IX_relocation_proposals_warehouse", index.GetDatabaseName());
        Assert.Equal(["tenant_id", "warehouse_id", "created_at"], index.Properties.Select(property => property.GetColumnName()));
        Assert.Equal([false, false, true], index.IsDescending!);
        // La FK a bodega la crea la migración a mano: el modelo no la conoce.
        Assert.Empty(proposal.GetForeignKeys());
    }

    [Fact]
    public void TheMovesAreAChildTableThatCascadesAndKeepsItsLinesInJsonb()
    {
        var move = Model().FindEntityType(typeof(RelocationMove))!;

        Assert.Equal(("relocation_moves", "wms"), (move.GetTableName(), move.GetSchema()));
        Assert.Equal(
            [
                "proposal_id:uuid:not null",
                "abc_class:character varying(1):not null",
                "units:numeric(18,6):not null",
                "lines:jsonb:not null",
                "rejection:character varying(40):null",
                "saved_meters_per_day:numeric(12,2):not null",
                "handling_unit_id:uuid:null",
                "task_id:uuid:null",
            ],
            new[]
            {
                "ProposalId", nameof(RelocationMove.AbcClass), nameof(RelocationMove.Units), nameof(RelocationMove.Lines),
                nameof(RelocationMove.Rejection), nameof(RelocationMove.SavedMetersPerDay), nameof(RelocationMove.HandlingUnitId),
                nameof(RelocationMove.TaskId),
            }.Select(name => Column(move, name)).ToArray());
        var foreignKey = Assert.Single(move.GetForeignKeys());
        Assert.Equal(
            ("FK_relocation_moves_proposal", DeleteBehavior.Cascade), (foreignKey.GetConstraintName(), foreignKey.DeleteBehavior));
        var check = Assert.Single(move.GetCheckConstraints());
        Assert.Equal(("CK_relocation_moves_rejection", "valid = (rejection IS NULL)"), (check.Name, check.Sql));
        var index = Assert.Single(move.GetIndexes());
        Assert.True(index.IsUnique);
        Assert.Equal("IX_relocation_moves_ordinal", index.GetDatabaseName());
        Assert.Equal(["proposal_id", "ordinal"], index.Properties.Select(property => property.GetColumnName()));
    }
}
