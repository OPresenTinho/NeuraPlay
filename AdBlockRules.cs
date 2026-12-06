using System.IO.Compression;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ultra_browser;

internal static class AdBlockRules
{
    internal const string ExtensionResourceName = "NeuraPlayUBlockLite";
    internal const string ExtensionDisplayName = "uBlock Origin Lite";
    internal const string ExtensionVersion = "2026.1204.2038";
    internal const string ExtensionArchiveSha256 = "B12E0D231BEE817EEEEA5DCB47747AC4C8B1B01D080E99F1037A58D9D6D2FA8B";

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

    internal static string EnsureBundledExtension(string dataDirectory, out bool refreshed)
    {
        var extensionRoot = Path.GetFullPath(Path.Combine(dataDirectory, "BrowserExtensions"));
        var extensionDirectory = Path.Combine(extensionRoot, "uBOLite");
        var manifestPath = Path.Combine(extensionDirectory, "manifest.json");
        var markerPath = Path.Combine(extensionDirectory, ".neura-extension.sha256");
        refreshed = !File.Exists(markerPath) || !File.Exists(manifestPath) ||
            !string.Equals(File.ReadAllText(markerPath).Trim(), ExtensionArchiveSha256, StringComparison.OrdinalIgnoreCase) ||
            !HasExpectedExtensionVersion(manifestPath);

        if (!refreshed)
            return extensionDirectory;

        Directory.CreateDirectory(extensionDirectory);
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(ExtensionResourceName)
            ?? throw new InvalidDataException("O pacote do bloqueador não foi incluído no Neura Play.");
        using var archiveBytes = new MemoryStream();
        resource.CopyTo(archiveBytes);
        var package = archiveBytes.ToArray();
        var actualHash = Convert.ToHexString(SHA256.HashData(package));
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actualHash), Convert.FromHexString(ExtensionArchiveSha256)))
            throw new InvalidDataException("A integridade do pacote do bloqueador não confere.");

        archiveBytes.Position = 0;
        using (var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Read, leaveOpen: true))
        {
            var safeRoot = Path.GetFullPath(extensionDirectory) + Path.DirectorySeparatorChar;
            foreach (var entry in archive.Entries)
            {
                var relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                var destination = Path.GetFullPath(Path.Combine(extensionDirectory, relativePath));
                if (!destination.StartsWith(safeRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("O pacote do bloqueador contém um caminho inválido.");

                if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.Open();
                using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.Read);
                input.CopyTo(output);
            }
        }

        if (!HasExpectedExtensionVersion(manifestPath))
            throw new InvalidDataException("A versão do bloqueador incluída não é a esperada.");
        File.WriteAllText(markerPath, ExtensionArchiveSha256);
        return extensionDirectory;
    }

    private static bool HasExpectedExtensionVersion(string manifestPath)
    {
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return manifest.RootElement.TryGetProperty("version", out var version) &&
                string.Equals(version.GetString(), ExtensionVersion, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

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

    internal static string? GetHostname(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return null;
        return uri.IdnHost.TrimEnd('.').ToLowerInvariant();
    }

    internal static string? NormalizeHostname(string? hostname)
    {
        var value = (hostname ?? "").Trim();
        if (value.Length == 0)
            return null;
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "https://" + value;
        return GetHostname(value);
    }

    internal static string? FindAllowedSite(string? pageAddress, IEnumerable<string> allowedHosts)
    {
        var host = GetHostname(pageAddress);
        if (host is null)
            return null;
        foreach (var allowed in allowedHosts)
        {
            var normalized = NormalizeHostname(allowed);
            if (normalized is not null && IsHostnameWithin(host, normalized))
                return normalized;
        }
        return null;
    }

    internal static bool IsHostnameWithin(string? hostname, string? parentHostname)
    {
        var host = NormalizeHostname(hostname);
        var parent = NormalizeHostname(parentHostname);
        return host is not null && parent is not null &&
            (string.Equals(host, parent, StringComparison.OrdinalIgnoreCase) ||
             host.EndsWith("." + parent, StringComparison.OrdinalIgnoreCase));
    }
}
