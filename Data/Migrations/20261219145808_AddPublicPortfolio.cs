using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPublicPortfolio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PortfolioBio",
                table: "photographers",
                type: "character varying(1500)",
                maxLength: 1500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PortfolioContactEmail",
                table: "photographers",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PortfolioLocation",
                table: "photographers",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PortfolioName",
                table: "photographers",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PortfolioPublished",
                table: "photographers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "portfolio_photos",
                columns: table => new
                {
                    PhotographerId = table.Column<Guid>(type: "uuid", nullable: false),
                    PhotoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_portfolio_photos", x => new { x.PhotographerId, x.PhotoId });
                    table.ForeignKey(
                        name: "FK_portfolio_photos_photographers_PhotographerId",
                        column: x => x.PhotographerId,
                        principalTable: "photographers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_portfolio_photos_photos_PhotoId",
                        column: x => x.PhotoId,
                        principalTable: "photos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_portfolio_photos_PhotoId",
                table: "portfolio_photos",
                column: "PhotoId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "portfolio_photos");

            migrationBuilder.DropColumn(
                name: "PortfolioBio",
                table: "photographers");

            migrationBuilder.DropColumn(
                name: "PortfolioContactEmail",
                table: "photographers");

            migrationBuilder.DropColumn(
                name: "PortfolioLocation",
                table: "photographers");

            migrationBuilder.DropColumn(
                name: "PortfolioName",
                table: "photographers");

            migrationBuilder.DropColumn(
                name: "PortfolioPublished",
                table: "photographers");
        }
    }
}
