namespace MomentBee.Api.Storage;

public static class DownloadArchiveFileStore
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "momentbee-download-archives");

    public static string PathFor(Guid jobId)
    {
        Directory.CreateDirectory(Root);
        return Path.Combine(Root, $"{jobId:N}.zip");
    }

    public static bool Exists(Guid jobId) => File.Exists(PathFor(jobId));

    public static void Delete(Guid jobId)
    {
        var path = PathFor(jobId);
        if (File.Exists(path)) File.Delete(path);
    }
}
