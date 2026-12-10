using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;
using Microsoft.Web.WebView2.Core;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;

namespace ultra_browser;

internal sealed class SessionData
{
    public int Version { get; set; } = 1;
    public int ActiveTabIndex { get; set; }
    public bool GamerMode { get; set; }
    public bool AdBlockEnabled { get; set; } = true;
    public List<string> AdBlockAllowedSites { get; set; } = [];
    public bool PasswordAutosaveEnabled { get; set; } = true;
    public bool ShareGoogleSession { get; set; }
    public bool ShowFavoritesBar { get; set; } = true;
    public string SearchEngine { get; set; } = "Google";
    public List<SavedTab> Tabs { get; set; } = [];
    public List<FavoriteEntry> Favorites { get; set; } = [];
    public List<string> FavoriteFolders { get; set; } = [];
    public Dictionary<string, double> SiteZoomFactors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<VaultTombstone> DeletedFavorites { get; set; } = [];
    public List<HistoryEntry> History { get; set; } = [];
}

internal sealed class SavedTab
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "Nova aba";
    public string? FaviconPng { get; set; }
    public bool KeepActive { get; set; }
}

internal sealed class FavoriteEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public string Folder { get; set; } = "";
}

internal sealed class HistoryEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime VisitedAt { get; set; } = DateTime.Now;
}

internal static class SessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static SessionData Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<SessionData>(File.ReadAllText(path), JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A backup is retained when saving, so an interrupted write can be recovered.
        }

        try
        {
            var backup = path + ".bak";
            if (File.Exists(backup))
                return JsonSerializer.Deserialize<SessionData>(File.ReadAllText(backup), JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Start with an empty session if both copies are damaged.
        }

        return new();
    }

    public static async Task SaveAsync(string path, SessionData data, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + ".tmp";
        var json = await Task.Run(() => JsonSerializer.Serialize(data, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);

        if (File.Exists(path))
        {
            try { File.Copy(path, path + ".bak", overwrite: true); }
            catch (IOException) { }
        }

        File.Move(tempPath, path, overwrite: true);
    }
}

internal sealed class BrowserTab
{
    public required TabItem Item { get; set; }
    public required Grid Surface { get; init; }
    public required TextBlock TitleBlock { get; set; }
    public TabPageIcon PageIcon { get; } = new();
    public Button? AudioButton { get; set; }
    public Border? ProfileBadge { get; set; }
    public TextBlock? KeepActiveIndicator { get; set; }
    public required MainWindow OwnerWindow { get; set; }
    public required BrowserProfile Profile { get; init; }
    public required BrowserProfileRuntime ProfileRuntime { get; init; }
    public bool UsesSharedGoogleProfile { get; set; }
    public required string Url { get; set; }
    public string Title { get; set; } = "Nova aba";
    public WebView2? WebView { get; set; }
    public BrowserTab? OpenerTab { get; set; }
    public bool IsLoading { get; set; }
    public Task? LoadTask { get; set; }
    public int RecoveryAttempts { get; set; }
    public DateTime LastSuccessfulNavigationUtc { get; set; }
    public string? LastInternalUrl { get; set; }
    public string? SettingsReturnUrl { get; set; }
    public string? SettingsMessageToken { get; set; }
    public string? ExtensionId { get; set; }
    public string? PendingAddressBarFileNavigation { get; set; }
    public EventHandler<CoreWebView2WebResourceRequestedEventArgs>? AdBlockResourceRequestedHandler { get; set; }
    public string? PrivateUserDataPath { get; set; }
    public CoreWebView2Environment? PrivateEnvironment { get; set; }
    public bool IsPrivate { get; init; }
    public bool KeepActive { get; set; }
    public bool IsPopupTargetPending { get; set; }
    public bool IsClosed { get; set; }
    public bool IsStartPage => string.IsNullOrWhiteSpace(Url) || Url is "about:ultra-start" or "about:neura-home";
    public bool IsHistoryPage => Url == "about:neura-history";
    public bool IsFavoritesPage => Url == "about:neura-favorites";
    public bool IsSettingsPage => Url == "about:neura-settings";
    public bool IsHelpPage => Url == "about:neura-help";
    public bool IsExtensionPage => ExtensionId is not null &&
        Uri.TryCreate(Url, UriKind.Absolute, out var extensionUri) &&
        extensionUri.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase) &&
        extensionUri.Host.Equals(ExtensionId, StringComparison.OrdinalIgnoreCase);
    public bool IsInternalPage => IsStartPage || IsHistoryPage || IsFavoritesPage || IsSettingsPage || IsHelpPage;
}

