using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Store.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DesktopAndMobileStoreBanner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "banner_file_id",
                schema: "store",
                table: "stores",
                newName: "desktop_banner_file_id");

            migrationBuilder.AddColumn<Guid>(
                name: "mobile_banner_file_id",
                schema: "store",
                table: "stores",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "mobile_banner_file_id",
                schema: "store",
                table: "stores");

            migrationBuilder.RenameColumn(
                name: "desktop_banner_file_id",
                schema: "store",
                table: "stores",
                newName: "banner_file_id");
        }
    }
}
