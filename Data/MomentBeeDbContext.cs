using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data.Entities;

namespace MomentBee.Api.Data;

public sealed class MomentBeeDbContext(DbContextOptions<MomentBeeDbContext> options) : DbContext(options)
{
    public DbSet<Photographer> Photographers => Set<Photographer>();
    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<EventAccessLink> EventAccessLinks => Set<EventAccessLink>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Photographer>(entity =>
        {
            entity.ToTable("photographers");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Email).HasMaxLength(320);
            entity.Property(x => x.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(x => x.UpdatedAt).HasColumnType("timestamp with time zone");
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
            entity.Property(x => x.Timezone).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(16).IsRequired();
            entity.HasIndex(x => x.PhotographerId);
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
            entity.HasOne(x => x.Event).WithMany(x => x.AccessLinks)
                .HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
