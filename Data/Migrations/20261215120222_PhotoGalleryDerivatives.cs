using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhotoGalleryDerivatives : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_photos_status",
                table: "photos");

            migrationBuilder.Sql("UPDATE photos SET \"Status\" = 'uploading' WHERE \"Status\" = 'processing';");

            migrationBuilder.AddColumn<string>(
                name: "GalleryObjectKey",
                table: "photos",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "GallerySizeBytes",
                table: "photos",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProcessingAttempts",
                table: "photos",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessingStartedAt",
                table: "photos",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ThumbnailObjectKey",
                table: "photos",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ThumbnailSizeBytes",
                table: "photos",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UploadObjectKey",
                table: "photos",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_photos_gallery_size_positive",
                table: "photos",
                sql: "\"GallerySizeBytes\" IS NULL OR \"GallerySizeBytes\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_photos_status",
                table: "photos",
                sql: "\"Status\" IN ('uploading','uploaded','processing','ready','failed','deleting','deleted')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_photos_thumbnail_size_positive",
                table: "photos",
                sql: "\"ThumbnailSizeBytes\" IS NULL OR \"ThumbnailSizeBytes\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE photos SET \"Status\" = 'processing' WHERE \"Status\" IN ('uploading','uploaded');");

            migrationBuilder.DropCheckConstraint(
                name: "ck_photos_gallery_size_positive",
                table: "photos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_photos_status",
                table: "photos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_photos_thumbnail_size_positive",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "GalleryObjectKey",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "GallerySizeBytes",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "ProcessingAttempts",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "ProcessingStartedAt",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "ThumbnailObjectKey",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "ThumbnailSizeBytes",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "UploadObjectKey",
                table: "photos");

            migrationBuilder.AddCheckConstraint(
                name: "ck_photos_status",
                table: "photos",
                sql: "\"Status\" IN ('processing','ready','failed','deleting','deleted')");
        }
    }
}
