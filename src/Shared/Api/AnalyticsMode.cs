namespace VyshBuild.Shared;

internal static class AnalyticsMode
{
    public static string Parse(string? mode) => mode switch
    {
        null or "all" => "all",
        "latest" => "latest",
        "best" => "best",
        _ => throw new ApiException(400, "Invalid report mode", "Use mode=all, mode=latest or mode=best.")
    };
}
