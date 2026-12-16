namespace MomentBee.Api.Data;

public static class PhotoPlanLimits
{
    public static int? AnnualPhotoLimit(string code) => code.Trim().ToLowerInvariant() switch
    {
        "basic" => 20_000,
        "standard" => 100_000,
        "essential" => 200_000,
        "premium" => 500_000,
        _ => null
    };
}
