using System.IO;
using System.Text.Json;
using System.Collections.Concurrent;
using Microsoft.Web.WebView2.Core;

namespace ultra_browser;

internal sealed class BrowserProfile
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Padrão";
}

internal sealed class BrowserProfileRuntime
{
    private readonly SemaphoreSlim _environmentLock = new(1, 1);

    public BrowserProfileRuntime(string profileId, SessionData session)
    {
        ProfileId = profileId;
        Favorites = session.Favorites ?? [];
        FavoriteFolders = session.FavoriteFolders ?? [];
        SiteZoomFactors = new Dictionary<string, double>(session.SiteZoomFactors ?? new(), StringComparer.OrdinalIgnoreCase);
        FavoriteFolders = FavoriteFolders.Where(folder => !string.IsNullOrWhiteSpace(folder)).Select(folder => folder.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        DeletedFavorites = session.DeletedFavorites ?? [];
        History = session.History ?? [];
        AdBlockEnabled = session.AdBlockEnabled;
        AdBlockAllowedSites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var host in session.AdBlockAllowedSites ?? [])
            if (AdBlockRules.NormalizeHostname(host) is { } normalizedHost)
                AdBlockAllowedSites.Add(normalizedHost);
        PasswordAutosaveEnabled = session.PasswordAutosaveEnabled;
        ShareGoogleSession = session.ShareGoogleSession;
        ShowFavoritesBar = session.ShowFavoritesBar;
        GamerMode = session.GamerMode;
        SearchEngine = session.SearchEngine is "Bing" or "DuckDuckGo" ? session.SearchEngine : "Google";
    }

    public string ProfileId { get; }
    public List<FavoriteEntry> Favorites { get; set; }
    public List<string> FavoriteFolders { get; set; }
    public Dictionary<string, double> SiteZoomFactors { get; }
    public List<VaultTombstone> DeletedFavorites { get; set; }
    public List<HistoryEntry> History { get; set; }
    public List<VaultCredential> VaultPasswords { get; set; } = [];
    public List<VaultTombstone> DeletedPasswords { get; set; } = [];
    public HashSet<string> AdBlockAllowedSites { get; set; }
    public bool AdBlockEnabled { get; set; }
    public bool PasswordAutosaveEnabled { get; set; }
    public bool ShareGoogleSession { get; set; }
    public bool ShowFavoritesBar { get; set; }
    public bool GamerMode { get; set; }
    public string SearchEngine { get; set; }
    public string? MasterPassword { get; set; }
    public bool VaultLoaded { get; set; }
    public SemaphoreSlim VaultLoadLock { get; } = new(1, 1);
    public CoreWebView2Environment? Environment { get; set; }
    public SemaphoreSlim SaveLock { get; } = new(1, 1);
    public SemaphoreSlim VaultSaveLock { get; } = new(1, 1);
    public SemaphoreSlim AdBlockExtensionLock { get; } = new(1, 1);

    public async Task<CoreWebView2Environment> EnsureEnvironmentAsync(Func<Task<CoreWebView2Environment>> create)
    {
        if (Environment is not null)
            return Environment;

        await _environmentLock.WaitAsync();
        try
        {
            Environment ??= await create();
            return Environment;
        }
        finally
        {
            _environmentLock.Release();
        }
    }
}

internal static class BrowserProfileRuntimeStore
{
    private static readonly ConcurrentDictionary<string, BrowserProfileRuntime> Profiles = new(StringComparer.OrdinalIgnoreCase);

    public static BrowserProfileRuntime GetOrCreate(string profileId, SessionData session) =>
        Profiles.GetOrAdd(profileId, id => new BrowserProfileRuntime(id, session));

    public static bool TryGet(string profileId, out BrowserProfileRuntime runtime) => Profiles.TryGetValue(profileId, out runtime!);
}

internal static class BrowserProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static List<BrowserProfile> Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return [new BrowserProfile()];

            var loaded = JsonSerializer.Deserialize<List<BrowserProfile>>(File.ReadAllText(path), JsonOptions) ?? [];
            var profiles = new List<BrowserProfile>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in loaded)
            {
                if (profile is null || !IsValidId(profile.Id) || !ids.Add(profile.Id))
                    continue;
                var name = NormalizeName(profile.Name);
                if (name.Length == 0)
                    name = profile.Id == "default" ? "Padrão" : "Perfil";
                profiles.Add(new BrowserProfile { Id = profile.Id, Name = name });
            }

            if (!ids.Contains("default"))
                profiles.Insert(0, new BrowserProfile());
            return profiles.Count == 0 ? [new BrowserProfile()] : profiles;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [new BrowserProfile()];
        }
    }

    public static void Save(string path, IReadOnlyCollection<BrowserProfile> profiles)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(profiles, JsonOptions);
        File.WriteAllText(path, json);
    }

    public static string GetDataDirectory(string root, BrowserProfile profile) => GetDataDirectory(root, profile.Id);

    public static string GetDataDirectory(string root, string profileId) => profileId == "default"
        ? root
        : Path.Combine(root, "Profiles", profileId);

    public static bool IsValidId(string? id) => id == "default" || Guid.TryParseExact(id, "N", out _);

    public static string NormalizeName(string? name)
    {
        var trimmed = (name ?? "").Trim();
        var safe = new string(trimmed.Where(character => !char.IsControl(character)).Take(32).ToArray());
        return safe.Trim();
    }
}

