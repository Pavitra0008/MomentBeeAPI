using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPhotoContentDeduplication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_photos_status",
                table: "photos");

            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "photos",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_photos_EventId_ContentHash",
                table: "photos",
                columns: new[] { "EventId", "ContentHash" },
                unique: true,
                filter: "\"ContentHash\" IS NOT NULL AND \"Status\" = 'ready'");

            migrationBuilder.CreateIndex(
                name: "IX_photos_UploadedByPhotographerId_ContentHash_Status",
                table: "photos",
                columns: new[] { "UploadedByPhotographerId", "ContentHash", "Status" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_photos_status",
                table: "photos",
                sql: "\"Status\" IN ('uploading','uploaded','processing','ready','failed','deleting','deleted','duplicate')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_photos_EventId_ContentHash",
                table: "photos");

            migrationBuilder.DropIndex(
                name: "IX_photos_UploadedByPhotographerId_ContentHash_Status",
                table: "photos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_photos_status",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "ContentHash",
                table: "photos");

            migrationBuilder.AddCheckConstraint(
                name: "ck_photos_status",
                table: "photos",
                sql: "\"Status\" IN ('uploading','uploaded','processing','ready','failed','deleting','deleted')");
        }
    }
}
