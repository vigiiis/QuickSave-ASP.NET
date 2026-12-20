namespace QuickSave.Utilities;

public static class UrlValidator
{
    private static readonly HashSet<string> SupportedHosts =
        new(StringComparer.OrdinalIgnoreCase)
    {
        "instagram.com",
        "www.instagram.com",

        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "youtu.be"
    };

    public static bool IsValid(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == "https"
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && SupportedHosts.Contains(uri.Host);
    }
}