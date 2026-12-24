using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MomentBee.Api.Data;

#nullable disable

namespace MomentBee.Api.Data.Migrations;

[DbContext(typeof(MomentBeeDbContext))]
[Migration("20261223120000_AddPortfolioWhatsAppNumber")]
public partial class AddPortfolioWhatsAppNumber : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PortfolioWhatsAppNumber",
            table: "photographers",
            type: "character varying(15)",
            maxLength: 15,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PortfolioWhatsAppNumber",
            table: "photographers");
    }
}
