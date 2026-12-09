namespace ultra_browser;

internal static class GoogleSessionSharing
{
    public static bool IsGoogleAccountPage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        (uri.Scheme is "https" or "http") &&
        ((uri.Host.Equals("google.com", StringComparison.OrdinalIgnoreCase)) ||
         uri.Host.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("google.com.br", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".google.com.br", StringComparison.OrdinalIgnoreCase));
}
