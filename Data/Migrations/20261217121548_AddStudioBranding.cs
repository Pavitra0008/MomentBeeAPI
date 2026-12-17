using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioBranding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StudioContactEmail",
                table: "photographers",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "StudioLogo",
                table: "photographers",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StudioName",
                table: "photographers",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StudioWebsite",
                table: "photographers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StudioContactEmail",
                table: "photographers");

            migrationBuilder.DropColumn(
                name: "StudioLogo",
                table: "photographers");

            migrationBuilder.DropColumn(
                name: "StudioName",
                table: "photographers");

            migrationBuilder.DropColumn(
                name: "StudioWebsite",
                table: "photographers");
        }
    }
}
