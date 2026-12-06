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
    // GitHub's public REST API rate limit can prevent automatic update checks on shared networks.
    // The stable-release download route resolves directly to an asset without using that API.
    private const string LatestReleaseUrl = "https://github.com/OPresenTinho/NeuraPlay/releases/latest/download/NeuraPlay-update.json";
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
        if (!root.TryGetProperty("version", out var versionElement)) return null;
        var versionText = versionElement.GetString()?.Trim();
        if (!Version.TryParse(versionText, out var version) || version <= CurrentVersion) return null;

        var expectedAsset = $"NeuraPlay-Setup-v{version}.exe";
        if (!root.TryGetProperty("installer", out var installerElement) || !string.Equals(installerElement.GetString(), expectedAsset, StringComparison.Ordinal)) return null;
        if (!root.TryGetProperty("downloadUrl", out var downloadElement) || !Uri.TryCreate(downloadElement.GetString(), UriKind.Absolute, out var uri)) return null;
        var expectedPath = $"/OPresenTinho/NeuraPlay/releases/download/v{version}/{expectedAsset}";
        if (uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) || !string.Equals(uri.AbsolutePath, expectedPath, StringComparison.Ordinal))
            return null;

        if (!root.TryGetProperty("size", out var sizeElement) || !sizeElement.TryGetInt64(out var size) || size < 100_000) return null;
        if (!root.TryGetProperty("sha256", out var digestElement)) return null;
        var digest = digestElement.GetString();
        if (digest is null || digest.Length != 64) return null;
        try
        {
            if (Convert.FromHexString(digest).Length != 32) return null;
        }
        catch (FormatException) { return null; }

        return new NeuraPlayRelease(version, uri, size, digest);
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
