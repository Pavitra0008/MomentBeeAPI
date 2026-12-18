using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEventFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FolderId",
                table: "photos",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "event_folders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    NameKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_event_folders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_event_folders_events_EventId",
                        column: x => x.EventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_photos_EventId_FolderId_CreatedAt_Id",
                table: "photos",
                columns: new[] { "EventId", "FolderId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_photos_FolderId",
                table: "photos",
                column: "FolderId");

            migrationBuilder.CreateIndex(
                name: "IX_event_folders_EventId_NameKey",
                table: "event_folders",
                columns: new[] { "EventId", "NameKey" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_photos_event_folders_FolderId",
                table: "photos",
                column: "FolderId",
                principalTable: "event_folders",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_photos_event_folders_FolderId",
                table: "photos");

            migrationBuilder.DropTable(
                name: "event_folders");

            migrationBuilder.DropIndex(
                name: "IX_photos_EventId_FolderId_CreatedAt_Id",
                table: "photos");

            migrationBuilder.DropIndex(
                name: "IX_photos_FolderId",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "FolderId",
                table: "photos");
        }
    }
}
