using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace ultra_browser;

internal sealed record NeuraPlayRelease(Version Version, Uri InstallerUri, long Size, string? Sha256);

internal static class NeuraPlayUpdater
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/OPresenTinho/NeuraPlay/releases/latest";
    private static readonly HttpClient Client = CreateClient();

    public static Version CurrentVersion => typeof(MainWindow).Assembly.GetName().Version ?? new Version(1, 0, 0);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NeuraPlayUpdater/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static bool ShouldCheck(string dataDirectory)
    {
        try
        {
            var path = Path.Combine(dataDirectory, "update-check.utc");
            if (!File.Exists(path)) return true;
            var last = DateTime.Parse(File.ReadAllText(path), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            return DateTime.UtcNow - last.ToUniversalTime() >= TimeSpan.FromHours(24);
        }
        catch { return true; }
    }

    public static void MarkChecked(string dataDirectory)
    {
        try
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(Path.Combine(dataDirectory, "update-check.utc"), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        catch { }
    }

    public static async Task<NeuraPlayRelease?> CheckAsync()
    {
        using var response = await Client.GetAsync(LatestReleaseUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.GetBoolean()) return null;
        if (!root.TryGetProperty("tag_name", out var tagElement)) return null;

        var tag = tagElement.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var versionText = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
        if (!Version.TryParse(versionText, out var version) || version <= CurrentVersion) return null;

        var expectedAsset = $"NeuraPlay-Setup-v{version}.exe";
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (!asset.TryGetProperty("name", out var name) || !string.Equals(name.GetString(), expectedAsset, StringComparison.Ordinal)) continue;
            if (!asset.TryGetProperty("browser_download_url", out var download) || !Uri.TryCreate(download.GetString(), UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) && !string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) && !string.Equals(uri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
                return null;
            var size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var parsedSize) ? parsedSize : 0;
            var digest = asset.TryGetProperty("digest", out var digestElement) ? digestElement.GetString() : null;
            if (digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true)
                digest = digest[7..];
            else
                digest = null;
            return new NeuraPlayRelease(version, uri, size, digest);
        }
        return null;
    }

    public static string? GetInstalledDirectory()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\NeuraPlay");
            var value = key?.GetValue("InstallLocation") as string;
            if (string.IsNullOrWhiteSpace(value)) return null;
            var directory = Path.GetFullPath(value);
            return File.Exists(Path.Combine(directory, "NeuraPlay.exe")) ? directory : null;
        }
        catch { return null; }
    }

    public static async Task<string> DownloadAsync(NeuraPlayRelease release, string dataDirectory)
    {
        var updateDirectory = Path.Combine(dataDirectory, "Updates");
        Directory.CreateDirectory(updateDirectory);
        var finalPath = Path.Combine(updateDirectory, $"NeuraPlay-Setup-v{release.Version}.exe");
        var partialPath = finalPath + ".download";
        using var response = await Client.GetAsync(release.InstallerUri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
        await using (var output = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await input.CopyToAsync(output).ConfigureAwait(false);

        var info = new FileInfo(partialPath);
        if (info.Length < 100_000 || release.Size > 0 && info.Length != release.Size)
        {
            File.Delete(partialPath);
            throw new InvalidDataException("O instalador baixado está incompleto.");
        }
        if (release.Sha256 is not null)
        {
            await using var file = File.OpenRead(partialPath);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file).ConfigureAwait(false));
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actual), Convert.FromHexString(release.Sha256)))
            {
                File.Delete(partialPath);
                throw new InvalidDataException("A assinatura de integridade do instalador não confere.");
            }
        }
        File.Move(partialPath, finalPath, overwrite: true);
        return finalPath;
    }
}
