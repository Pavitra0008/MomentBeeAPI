using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEventOwnerPagingIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_events_PhotographerId",
                table: "events");

            migrationBuilder.CreateIndex(
                name: "IX_events_PhotographerId_CreatedAt_Id",
                table: "events",
                columns: new[] { "PhotographerId", "CreatedAt", "Id" },
                descending: new[] { false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_events_PhotographerId_CreatedAt_Id",
                table: "events");

            migrationBuilder.CreateIndex(
                name: "IX_events_PhotographerId",
                table: "events",
                column: "PhotographerId");
        }
    }
}
