using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Platform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRequestFailuresOccurredAtIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_request_failures_occurred_at",
                schema: "platform",
                table: "request_failures",
                column: "occurred_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_request_failures_occurred_at",
                schema: "platform",
                table: "request_failures");
        }
    }
}
