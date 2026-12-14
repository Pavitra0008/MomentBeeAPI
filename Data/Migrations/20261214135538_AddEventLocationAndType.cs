using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MomentBee.Api.Data;

#nullable disable

namespace MomentBee.Api.Data.Migrations;

[DbContext(typeof(MomentBeeDbContext))]
[Migration("20261214135538_AddEventLocationAndType")]
public partial class AddEventLocationAndType : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "EventType",
            table: "events",
            type: "character varying(80)",
            maxLength: 80,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Location",
            table: "events",
            type: "character varying(160)",
            maxLength: 160,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "EventType", table: "events");
        migrationBuilder.DropColumn(name: "Location", table: "events");
    }
}
