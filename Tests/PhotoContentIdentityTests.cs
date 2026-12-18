using System.Text;
using MomentBee.Api.Storage;
using Xunit;

namespace MomentBee.Tests;

public sealed class PhotoContentIdentityTests
{
    [Fact]
    public async Task IdenticalBytesHaveTheSameIdentityRegardlessOfFilename()
    {
        using var first = new MemoryStream(Encoding.UTF8.GetBytes("photo bytes"));
        using var second = new MemoryStream(Encoding.UTF8.GetBytes("photo bytes"));
        using var different = new MemoryStream(Encoding.UTF8.GetBytes("other photo bytes"));
        var hash = await PhotoContentIdentity.HashAsync(first, CancellationToken.None);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, await PhotoContentIdentity.HashAsync(second, CancellationToken.None));
        Assert.NotEqual(hash, await PhotoContentIdentity.HashAsync(different, CancellationToken.None));
    }

    [Fact]
    public void StorageKeysAreScopedToThePhotographer()
    {
        const string hash = "abc";
        Assert.NotEqual(PhotoContentIdentity.SharedPrefix(Guid.NewGuid(), hash),
            PhotoContentIdentity.SharedPrefix(Guid.NewGuid(), hash));
    }
}
