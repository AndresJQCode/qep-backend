using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatingProfileFingerprint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "engine_version",
                schema: "wms",
                table: "operating_profile_versions",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "profile_fingerprint",
                schema: "wms",
                table: "operating_profile_versions",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_operating_profile_versions_fingerprint",
                schema: "wms",
                table: "operating_profile_versions",
                sql: "(profile_fingerprint IS NULL AND engine_version IS NULL) OR (profile_fingerprint ~ '^PRM-[0-9A-F]{6}$' AND engine_version <> '')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_operating_profile_versions_fingerprint",
                schema: "wms",
                table: "operating_profile_versions");

            migrationBuilder.DropColumn(
                name: "engine_version",
                schema: "wms",
                table: "operating_profile_versions");

            migrationBuilder.DropColumn(
                name: "profile_fingerprint",
                schema: "wms",
                table: "operating_profile_versions");
        }
    }
}
