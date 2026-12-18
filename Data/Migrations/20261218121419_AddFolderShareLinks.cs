using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFolderShareLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FolderId",
                table: "event_access_links",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_event_access_links_EventId_FolderId",
                table: "event_access_links",
                columns: new[] { "EventId", "FolderId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_event_access_links_EventId_FolderId",
                table: "event_access_links");

            migrationBuilder.DropColumn(
                name: "FolderId",
                table: "event_access_links");
        }
    }
}
