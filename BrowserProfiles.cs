using System.IO;
using System.Text.Json;

namespace ultra_browser;

internal sealed class BrowserProfile
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Padrão";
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

    public static string GetDataDirectory(string root, BrowserProfile profile) => profile.Id == "default"
        ? root
        : Path.Combine(root, "Profiles", profile.Id);

    public static bool IsValidId(string? id) => id == "default" || Guid.TryParseExact(id, "N", out _);

    public static string NormalizeName(string? name)
    {
        var trimmed = (name ?? "").Trim();
        var safe = new string(trimmed.Where(character => !char.IsControl(character)).Take(32).ToArray());
        return safe.Trim();
    }
}
