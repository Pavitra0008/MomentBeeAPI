using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhotoPagingAndBulkDownloads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "download_jobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedByPhotographerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequesterAccessLinkId = table.Column<Guid>(type: "uuid", nullable: true),
                    Scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PhotoCount = table.Column<int>(type: "integer", nullable: false),
                    ArchiveObjectKey = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    ArchiveSizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_download_jobs", x => x.Id);
                    table.CheckConstraint("ck_download_jobs_photo_count", "\"PhotoCount\" > 0");
                    table.CheckConstraint("ck_download_jobs_requester", "(\"RequestedByPhotographerId\" IS NOT NULL) <> (\"RequesterAccessLinkId\" IS NOT NULL)");
                    table.CheckConstraint("ck_download_jobs_scope", "\"Scope\" IN ('selected','all_event')");
                    table.CheckConstraint("ck_download_jobs_status", "\"Status\" IN ('queued','processing','ready','failed','expired','cancelled')");
                    table.ForeignKey(
                        name: "FK_download_jobs_event_access_links_RequesterAccessLinkId",
                        column: x => x.RequesterAccessLinkId,
                        principalTable: "event_access_links",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_download_jobs_events_EventId",
                        column: x => x.EventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_download_jobs_photographers_RequestedByPhotographerId",
                        column: x => x.RequestedByPhotographerId,
                        principalTable: "photographers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "photos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    UploadedByPhotographerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ObjectKey = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    OriginalFilename = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ContentType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: true),
                    CapturedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_photos", x => x.Id);
                    table.CheckConstraint("ck_photos_height_positive", "\"Height\" IS NULL OR \"Height\" > 0");
                    table.CheckConstraint("ck_photos_size_positive", "\"SizeBytes\" > 0");
                    table.CheckConstraint("ck_photos_status", "\"Status\" IN ('processing','ready','failed','deleting','deleted')");
                    table.CheckConstraint("ck_photos_width_positive", "\"Width\" IS NULL OR \"Width\" > 0");
                    table.ForeignKey(
                        name: "FK_photos_events_EventId",
                        column: x => x.EventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_photos_photographers_UploadedByPhotographerId",
                        column: x => x.UploadedByPhotographerId,
                        principalTable: "photographers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "plan_entitlements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PhotographerId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CanDownloadAllEventPhotos = table.Column<bool>(type: "boolean", nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plan_entitlements", x => x.Id);
                    table.CheckConstraint("ck_plan_entitlements_status", "\"Status\" IN ('active','past_due','cancelled','expired')");
                    table.ForeignKey(
                        name: "FK_plan_entitlements_photographers_PhotographerId",
                        column: x => x.PhotographerId,
                        principalTable: "photographers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "download_job_photos",
                columns: table => new
                {
                    DownloadJobId = table.Column<Guid>(type: "uuid", nullable: false),
                    PhotoId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_download_job_photos", x => new { x.DownloadJobId, x.PhotoId });
                    table.ForeignKey(
                        name: "FK_download_job_photos_download_jobs_DownloadJobId",
                        column: x => x.DownloadJobId,
                        principalTable: "download_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_download_job_photos_photos_PhotoId",
                        column: x => x.PhotoId,
                        principalTable: "photos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_download_job_photos_PhotoId",
                table: "download_job_photos",
                column: "PhotoId");

            migrationBuilder.CreateIndex(
                name: "IX_download_jobs_EventId",
                table: "download_jobs",
                column: "EventId");

            migrationBuilder.CreateIndex(
                name: "IX_download_jobs_RequestedByPhotographerId",
                table: "download_jobs",
                column: "RequestedByPhotographerId");

            migrationBuilder.CreateIndex(
                name: "IX_download_jobs_RequesterAccessLinkId",
                table: "download_jobs",
                column: "RequesterAccessLinkId");

            migrationBuilder.CreateIndex(
                name: "IX_download_jobs_Status_CreatedAt",
                table: "download_jobs",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_photos_EventId_Status_CreatedAt_Id",
                table: "photos",
                columns: new[] { "EventId", "Status", "CreatedAt", "Id" },
                descending: new[] { false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "IX_photos_UploadedByPhotographerId_CreatedAt",
                table: "photos",
                columns: new[] { "UploadedByPhotographerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_plan_entitlements_PhotographerId_Status_ExpiresAt",
                table: "plan_entitlements",
                columns: new[] { "PhotographerId", "Status", "ExpiresAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "download_job_photos");

            migrationBuilder.DropTable(
                name: "plan_entitlements");

            migrationBuilder.DropTable(
                name: "download_jobs");

            migrationBuilder.DropTable(
                name: "photos");
        }
    }
}
