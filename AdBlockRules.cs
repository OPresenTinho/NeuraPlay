namespace ultra_browser;

internal static class AdBlockRules
{
    private static readonly HashSet<string> Domains = new(StringComparer.OrdinalIgnoreCase)
    {
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "googletagservices.com",
        "adservice.google.com",
        "amazon-adsystem.com",
        "adnxs.com",
        "adform.net",
        "adsrvr.org",
        "criteo.com",
        "criteo.net",
        "taboola.com",
        "outbrain.com",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "smartadserver.com",
        "scorecardresearch.com",
        "quantserve.com",
        "media.net",
        "adroll.com",
        "yieldmo.com",
        "contextweb.com",
        "lijit.com",
        "sharethrough.com",
        "adcolony.com",
        "inmobi.com",
        "ironsrc.com",
        "vungle.com",
        "applovin.com"
    };

    // The wildcard catches candidate hostnames; ShouldBlock validates the hostname boundary.
    internal static IReadOnlyList<string> RequestFilters { get; } = Domains
        .Order(StringComparer.OrdinalIgnoreCase)
        .Select(domain => $"*://*{domain}/*")
        .ToArray();

    internal static bool ShouldBlock(string requestUri)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return false;

        var host = uri.IdnHost.TrimEnd('.');
        if (Domains.Contains(host))
            return true;

        var dot = host.IndexOf('.');
        while (dot >= 0 && dot < host.Length - 1)
        {
            if (Domains.Contains(host[(dot + 1)..]))
                return true;
            dot = host.IndexOf('.', dot + 1);
        }

        return false;
    }
}
