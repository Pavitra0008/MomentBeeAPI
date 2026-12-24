using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data.Entities;

namespace MomentBee.Api.Data;

public sealed class MomentBeeDbContext(DbContextOptions<MomentBeeDbContext> options) : DbContext(options)
{
    public DbSet<LocalCredential> LocalCredentials => Set<LocalCredential>();
    public DbSet<Photographer> Photographers => Set<Photographer>();
    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<EventAccessLink> EventAccessLinks => Set<EventAccessLink>();
    public DbSet<PortfolioUpload> PortfolioUploads => Set<PortfolioUpload>();
    public DbSet<PortfolioPhoto> PortfolioPhotos => Set<PortfolioPhoto>();
    public DbSet<Photo> Photos => Set<Photo>();
    public DbSet<EventFolder> EventFolders => Set<EventFolder>();
    public DbSet<PlanEntitlement> PlanEntitlements => Set<PlanEntitlement>();
    public DbSet<PaymentOrder> PaymentOrders => Set<PaymentOrder>();
    public DbSet<DownloadJob> DownloadJobs => Set<DownloadJob>();
    public DbSet<DownloadJobPhoto> DownloadJobPhotos => Set<DownloadJobPhoto>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PaymentOrder>(entity =>
        {
            entity.ToTable("payment_orders");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.PlanCode).HasMaxLength(64).IsRequired();
            entity.Property(x => x.OfferCode).HasMaxLength(32);
            entity.Property(x => x.RazorpayOrderId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.RazorpayPaymentId).HasMaxLength(100);
            entity.Property(x => x.Status).HasMaxLength(16).IsRequired();
            entity.HasIndex(x => x.RazorpayOrderId).IsUnique();
            entity.HasIndex(x => x.RazorpayPaymentId).IsUnique();
            entity.HasIndex(x => new { x.PhotographerId, x.OfferCode }).IsUnique();
            entity.HasIndex(x => new { x.PhotographerId, x.CreatedAt });
            entity.HasOne<Photographer>().WithMany().HasForeignKey(x => x.PhotographerId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Photographer>(entity =>
        {
            entity.ToTable("photographers");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Email).HasMaxLength(320);
            entity.Property(x => x.StudioName).HasMaxLength(160);
            entity.Property(x => x.StudioContactEmail).HasMaxLength(320);
            entity.Property(x => x.StudioWebsite).HasMaxLength(500);
            entity.Property(x => x.PortfolioLayout).HasMaxLength(16).IsRequired().HasDefaultValue("justified");
            entity.Property(x => x.PortfolioName).HasMaxLength(160);
            entity.Property(x => x.PortfolioBio).HasMaxLength(1500);
            entity.Property(x => x.PortfolioContactEmail).HasMaxLength(320);
            entity.Property(x => x.PortfolioWhatsAppNumber).HasMaxLength(15);
            entity.Property(x => x.PortfolioLocation).HasMaxLength(160);
            entity.Property(x => x.WatermarkText).HasMaxLength(80);
            entity.Property(x => x.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(x => x.UpdatedAt).HasColumnType("timestamp with time zone");
        });

        modelBuilder.Entity<PortfolioUpload>(entity =>
        {
            entity.ToTable("portfolio_uploads");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ObjectKey).HasMaxLength(1024).IsRequired();
            entity.Property(x => x.ThumbnailKey).HasMaxLength(1024).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.HasIndex(x => new { x.PhotographerId, x.CreatedAt });
            entity.HasOne<Photographer>().WithMany().HasForeignKey(x => x.PhotographerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PortfolioPhoto>(entity =>
        {
            entity.ToTable("portfolio_photos");
            entity.HasKey(x => new { x.PhotographerId, x.PhotoId });
            entity.HasOne<Photographer>().WithMany().HasForeignKey(x => x.PhotographerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Photo).WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LocalCredential>(entity =>
        {
            entity.ToTable("local_credentials");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(32).IsRequired();
            entity.Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
            entity.HasIndex(x => x.UserId).IsUnique();
            entity.HasIndex(x => x.PhotographerId).IsUnique();
            entity.HasOne(x => x.Photographer).WithMany().HasForeignKey(x => x.PhotographerId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ExternalIdentity>(entity =>
        {
            entity.ToTable("external_identities");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Provider).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ProviderSubject).HasMaxLength(256).IsRequired();
            entity.HasIndex(x => new { x.Provider, x.ProviderSubject }).IsUnique();
            entity.HasOne(x => x.Photographer).WithMany(x => x.ExternalIdentities)
                .HasForeignKey(x => x.PhotographerId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Event>(entity =>
        {
            entity.ToTable("events", table => table.HasCheckConstraint("ck_events_status", "\"Status\" IN ('draft','active','archived','deleting','deleted')"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.Property(x => x.GuestLayout).HasMaxLength(16).IsRequired().HasDefaultValue("justified");
            entity.Property(x => x.Location).HasMaxLength(160);
            entity.Property(x => x.EventType).HasMaxLength(80);
            entity.Property(x => x.Timezone).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(16).IsRequired().IsConcurrencyToken();
            entity.HasIndex(x => new { x.PhotographerId, x.CreatedAt, x.Id }).IsDescending(false, true, true);
            entity.HasOne(x => x.Photographer).WithMany(x => x.Events)
                .HasForeignKey(x => x.PhotographerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EventAccessLink>(entity =>
        {
            entity.ToTable("event_access_links");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            entity.Property(x => x.PinHash).HasMaxLength(256);
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => new { x.EventId, x.ExpiresAt });
            entity.HasIndex(x => new { x.EventId, x.FolderId });
            entity.HasOne(x => x.Event).WithMany(x => x.AccessLinks)
                .HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EventFolder>(entity =>
        {
            entity.ToTable("event_folders");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(80).IsRequired();
            entity.Property(x => x.NameKey).HasMaxLength(80).IsRequired();
            entity.HasIndex(x => new { x.EventId, x.NameKey }).IsUnique();
            entity.HasOne<Event>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Photo>(entity =>
        {
            entity.ToTable("photos", table =>
            {
                table.HasCheckConstraint("ck_photos_size_positive", "\"SizeBytes\" > 0");
                table.HasCheckConstraint("ck_photos_gallery_size_positive", "\"GallerySizeBytes\" IS NULL OR \"GallerySizeBytes\" > 0");
                table.HasCheckConstraint("ck_photos_thumbnail_size_positive", "\"ThumbnailSizeBytes\" IS NULL OR \"ThumbnailSizeBytes\" > 0");
                table.HasCheckConstraint("ck_photos_status", "\"Status\" IN ('uploading','uploaded','processing','ready','failed','deleting','deleted','duplicate')");
                table.HasCheckConstraint("ck_photos_width_positive", "\"Width\" IS NULL OR \"Width\" > 0");
                table.HasCheckConstraint("ck_photos_height_positive", "\"Height\" IS NULL OR \"Height\" > 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ObjectKey).HasMaxLength(1024).IsRequired();
            entity.Property(x => x.ContentHash).HasMaxLength(64);
            entity.HasIndex(x => new { x.EventId, x.ContentHash }).IsUnique()
                .HasFilter("\"ContentHash\" IS NOT NULL AND \"Status\" = 'ready'");
            entity.HasIndex(x => new { x.UploadedByPhotographerId, x.ContentHash, x.Status });
            entity.HasOne<EventFolder>().WithMany().HasForeignKey(x => x.FolderId).OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(x => new { x.EventId, x.FolderId, x.CreatedAt, x.Id });
            entity.Property(x => x.UploadObjectKey).HasMaxLength(1024);
            entity.Property(x => x.OriginalObjectKey).HasMaxLength(1024);
            entity.Property(x => x.GalleryObjectKey).HasMaxLength(1024);
            entity.Property(x => x.ThumbnailObjectKey).HasMaxLength(1024);
            entity.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
            entity.Property(x => x.OriginalFilename).HasMaxLength(512);
            entity.Property(x => x.Status).HasMaxLength(16).IsRequired().IsConcurrencyToken();
            entity.HasIndex(x => new { x.EventId, x.Status, x.CreatedAt, x.Id }).IsDescending(false, false, true, true);
            entity.HasIndex(x => new { x.UploadedByPhotographerId, x.CreatedAt });
            entity.HasOne(x => x.Event).WithMany(x => x.Photos).HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.UploadedByPhotographer).WithMany().HasForeignKey(x => x.UploadedByPhotographerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PlanEntitlement>(entity =>
        {
            entity.ToTable("plan_entitlements", table => table.HasCheckConstraint("ck_plan_entitlements_status", "\"Status\" IN ('active','past_due','cancelled','expired')"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.PlanCode).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(16).IsRequired().IsConcurrencyToken();
            entity.HasIndex(x => new { x.PhotographerId, x.Status, x.ExpiresAt });
            entity.HasOne(x => x.Photographer).WithMany(x => x.PlanEntitlements).HasForeignKey(x => x.PhotographerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DownloadJob>(entity =>
        {
            entity.ToTable("download_jobs", table =>
            {
                table.HasCheckConstraint("ck_download_jobs_scope", "\"Scope\" IN ('selected','all_event')");
                table.HasCheckConstraint("ck_download_jobs_status", "\"Status\" IN ('queued','processing','ready','failed','expired','cancelled')");
                table.HasCheckConstraint("ck_download_jobs_photo_count", "\"PhotoCount\" > 0");
                table.HasCheckConstraint("ck_download_jobs_requester", "(\"RequestedByPhotographerId\" IS NOT NULL) <> (\"RequesterAccessLinkId\" IS NOT NULL)");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Scope).HasMaxLength(16).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(16).IsRequired();
            entity.Property(x => x.ArchiveObjectKey).HasMaxLength(1024);
            entity.HasIndex(x => new { x.Status, x.CreatedAt });
            entity.HasOne(x => x.Event).WithMany(x => x.DownloadJobs).HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.RequestedByPhotographer).WithMany(x => x.DownloadJobs).HasForeignKey(x => x.RequestedByPhotographerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.RequesterAccessLink).WithMany(x => x.DownloadJobs).HasForeignKey(x => x.RequesterAccessLinkId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DownloadJobPhoto>(entity =>
        {
            entity.ToTable("download_job_photos");
            entity.HasKey(x => new { x.DownloadJobId, x.PhotoId });
            entity.HasOne(x => x.DownloadJob).WithMany(x => x.Photos).HasForeignKey(x => x.DownloadJobId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Photo).WithMany(x => x.DownloadJobs).HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
