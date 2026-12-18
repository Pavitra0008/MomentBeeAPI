using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MomentBee.Api.Controllers;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using MomentBee.Api.Storage;
using Npgsql;
using Xunit;

namespace MomentBee.Tests;

public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MOMENTBEE_TEST_DATABASE")))
            Skip = "Set MOMENTBEE_TEST_DATABASE to a disposable local PostgreSQL database.";
    }
}

// Requires an explicitly supplied, disposable PostgreSQL database.
public sealed class GuestGalleryIntegrationTests
{
    [DatabaseFact]
    public async Task PagesAreStableAndConcurrentReadersCanOpenTheGallery()
    {
        var connection = Environment.GetEnvironmentVariable("MOMENTBEE_TEST_DATABASE");
        if (string.IsNullOrWhiteSpace(connection)) return;
        var settings = new NpgsqlConnectionStringBuilder(connection);
        if (settings.Host != "127.0.0.1" || !(settings.Database?.StartsWith("momentbee_test_", StringComparison.Ordinal) ?? false))
            throw new InvalidOperationException("Integration tests require a disposable local momentbee_test_ database.");

        var options = new DbContextOptionsBuilder<MomentBeeDbContext>().UseNpgsql(connection).Options;
        const string token = "integration-test-token-with-at-least-32-characters";
        const string folderToken = "integration-folder-token-with-at-least-32-characters";
        var photographer = new Photographer { DisplayName = "Test studio" };
        var ev = new Event { Name = "Test event", PhotographerId = photographer.Id, Status = "active", GuestGalleryEnabled = true };
        var folder = new EventFolder { EventId = ev.Id, Name = "Haldi", NameKey = "HALDI" };
        var timestamp = DateTimeOffset.UtcNow;
        await using (var seed = new MomentBeeDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Add(photographer);
            seed.Add(ev);
            seed.Add(folder);
            seed.Add(new EventAccessLink { EventId = ev.Id, TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))) });
            seed.Add(new EventAccessLink { EventId = ev.Id, FolderId = folder.Id, TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folderToken))) });
            for (var i = 0; i < 125; i++)
                seed.Add(new Photo { EventId = ev.Id, UploadedByPhotographerId = photographer.Id,
                    ObjectKey = $"events/{ev.Id:N}/photos/{i}/display.webp", ContentType = "image/webp",
                    Status = "ready", SizeBytes = 100, CreatedAt = timestamp, FolderId = i < 60 ? folder.Id : null });
            await seed.SaveChangesAsync();
        }

        using var storage = new R2PhotoStorage(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:R2:AccountId"] = new string('a', 32), ["Storage:R2:Bucket"] = "test-bucket",
            ["Storage:R2:AccessKeyId"] = "testkey", ["Storage:R2:SecretAccessKey"] = "testsecret"
        }).Build());
        async Task<PublicGalleryController.PublicGallery> Page(string? cursor)
        {
            await using var db = new MomentBeeDbContext(options);
            var controller = new PublicGalleryController(db, storage, NullLogger<PublicGalleryController>.Instance);
            var result = await controller.GetForEvent(ev.Id, token, 50, cursor, null, CancellationToken.None);
            return Assert.IsType<PublicGalleryController.PublicGallery>(Assert.IsType<OkObjectResult>(result.Result).Value);
        }

        var first = await Page(null);
        var second = await Page(first.NextCursor);
        var third = await Page(second.NextCursor);
        Assert.Equal(125, first.PhotoCount);
        Assert.Equal(new[] { 50, 50, 25 }, new[] { first.Photos.Count, second.Photos.Count, third.Photos.Count });
        Assert.False(third.HasMore);
        Assert.Equal(125, first.Photos.Concat(second.Photos).Concat(third.Photos).Select(p => p.Id).Distinct().Count());
        await using (var db = new MomentBeeDbContext(options))
        {
            var controller = new PublicGalleryController(db, storage, NullLogger<PublicGalleryController>.Instance);
            var filtered = await controller.GetForEvent(ev.Id, token, 100, null, folder.Id, CancellationToken.None);
            var gallery = Assert.IsType<PublicGalleryController.PublicGallery>(Assert.IsType<OkObjectResult>(filtered.Result).Value);
            Assert.Equal(60, gallery.Photos.Count);
            Assert.All(gallery.Photos, photo => Assert.Equal(folder.Id, photo.FolderId));
            Assert.Equal(60, Assert.Single(gallery.Folders).PhotoCount);
            var missing = await controller.GetForEvent(ev.Id, token, 100, null, Guid.NewGuid(), CancellationToken.None);
            Assert.IsType<NotFoundResult>(missing.Result);
            var scoped = await controller.GetForEvent(ev.Id, folderToken, 100, null, null, CancellationToken.None);
            var folderGallery = Assert.IsType<PublicGalleryController.PublicGallery>(Assert.IsType<OkObjectResult>(scoped.Result).Value);
            Assert.Equal(folder.Id, folderGallery.SharedFolderId);
            Assert.Equal(60, folderGallery.PhotoCount);
            Assert.All(folderGallery.Photos, photo => Assert.Equal(folder.Id, photo.FolderId));
            Assert.Equal(folder.Id, Assert.Single(folderGallery.Folders).Id);
            var escape = await controller.GetForEvent(ev.Id, folderToken, 100, null, Guid.NewGuid(), CancellationToken.None);
            Assert.IsType<NotFoundResult>(escape.Result);
        }

        var concurrent = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Page(null)));
        Assert.All(concurrent, page => Assert.Equal(first.Photos.Select(p => p.Id), page.Photos.Select(p => p.Id)));
    }
}


