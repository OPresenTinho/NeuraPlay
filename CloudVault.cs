using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ultra_browser;

internal sealed class VaultCredential
{
    public string Site { get; set; } = "";
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string DisplayLabel => $"{(string.IsNullOrWhiteSpace(Name) ? Site : Name)}  ·  {Username}";
}

internal sealed class CloudVaultPayload
{
    public int Version { get; set; } = 1;
    public string DeviceId { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<FavoriteEntry> Favorites { get; set; } = [];
    public List<VaultCredential> Passwords { get; set; } = [];
    public List<VaultTombstone> DeletedFavorites { get; set; } = [];
    public List<VaultTombstone> DeletedPasswords { get; set; } = [];
}

internal sealed class VaultTombstone
{
    public string Key { get; set; } = "";
    public DateTime RemovedAt { get; set; } = DateTime.UtcNow;
}

internal sealed class EncryptedVaultFile
{
    public int Version { get; set; } = 1;
    public int Iterations { get; set; } = 600_000;
    public string Salt { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Ciphertext { get; set; } = "";
    public string Tag { get; set; } = "";
}

internal static class CloudVaultStore
{
    private const int Pbkdf2Iterations = 600_000;
    private const int KeySize = 32;
    private const int TagSize = 16;
    private const string AssociatedDataText = "Neura Play encrypted sync vault v1";
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes(AssociatedDataText);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static async Task SaveAsync(string path, CloudVaultPayload payload, string masterPassword)
    {
        var serialized = await Task.Run(() => Encrypt(payload, masterPassword));
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, serialized, Encoding.UTF8);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (IOException) { }
        }
    }

    public static async Task<CloudVaultPayload> LoadAsync(string path, string masterPassword)
    {
        var serialized = await File.ReadAllTextAsync(path, Encoding.UTF8);
        return await Task.Run(() => Decrypt(serialized, masterPassword));
    }

    public static CloudVaultPayload MergePayloads(string deviceId, IEnumerable<CloudVaultPayload> payloads)
    {
        var sources = payloads.ToList();
        var deletedFavorites = (sources.SelectMany(item => item.DeletedFavorites ?? []))
            .Where(item => !string.IsNullOrWhiteSpace(item.Key))
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => ToUtc(item.RemovedAt)).First())
            .ToList();
        var deletedPasswords = (sources.SelectMany(item => item.DeletedPasswords ?? []))
            .Where(item => !string.IsNullOrWhiteSpace(item.Key))
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => ToUtc(item.RemovedAt)).First())
            .ToList();

        var favoriteDeletes = deletedFavorites.ToDictionary(item => item.Key.Trim(), item => ToUtc(item.RemovedAt), StringComparer.OrdinalIgnoreCase);
        var favorites = sources.SelectMany(item => item.Favorites ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.Url))
            .GroupBy(item => item.Url.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => ToUtc(item.AddedAt)).First())
            .Where(item => !favoriteDeletes.TryGetValue(item.Url.Trim(), out var removedAt) || ToUtc(item.AddedAt) > removedAt)
            .OrderByDescending(item => ToUtc(item.AddedAt))
            .ToList();

        static string PasswordKey(VaultCredential item) => $"{item.Site.Trim().ToLowerInvariant()}\0{item.Username.Trim().ToLowerInvariant()}";
        var passwordDeletes = deletedPasswords.ToDictionary(item => item.Key, item => ToUtc(item.RemovedAt), StringComparer.OrdinalIgnoreCase);
        var passwords = sources.SelectMany(item => item.Passwords ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.Site) && !string.IsNullOrWhiteSpace(item.Password))
            .GroupBy(PasswordKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => ToUtc(item.UpdatedAt)).First())
            .Where(item => !passwordDeletes.TryGetValue(PasswordKey(item), out var removedAt) || ToUtc(item.UpdatedAt) > removedAt)
            .OrderBy(item => item.Site, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CloudVaultPayload
        {
            DeviceId = deviceId,
            UpdatedAt = DateTime.UtcNow,
            Favorites = favorites,
            Passwords = passwords,
            DeletedFavorites = deletedFavorites,
            DeletedPasswords = deletedPasswords
        };
    }

    private static DateTime ToUtc(DateTime value) => (value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime());

    public static CloudVaultPayload Decrypt(string serialized, string masterPassword)
    {
        var envelope = JsonSerializer.Deserialize<EncryptedVaultFile>(serialized, JsonOptions)
            ?? throw new InvalidDataException("Arquivo de cofre vazio ou inválido.");
        if (envelope.Version != 1)
            throw new InvalidDataException("Esta versão do cofre não é compatível.");

        byte[] salt;
        byte[] nonce;
        byte[] ciphertext;
        byte[] tag;
        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Nonce);
            ciphertext = Convert.FromBase64String(envelope.Ciphertext);
            tag = Convert.FromBase64String(envelope.Tag);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("Arquivo de cofre danificado.", ex);
        }
        if (salt.Length != 16 || nonce.Length != 12 || tag.Length != TagSize)
            throw new InvalidDataException("Arquivo de cofre incompleto.");

        if (envelope.Iterations is < 100_000 or > 1_000_000)
            throw new InvalidDataException("Parâmetros de criptografia inválidos.");
        var key = Rfc2898DeriveBytes.Pbkdf2(masterPassword.AsSpan(), salt, envelope.Iterations, HashAlgorithmName.SHA256, KeySize);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);
            return JsonSerializer.Deserialize<CloudVaultPayload>(plaintext, JsonOptions)
                ?? throw new InvalidDataException("Conteúdo do cofre vazio ou inválido.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static string Encrypt(CloudVaultPayload payload, string masterPassword)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var key = Rfc2898DeriveBytes.Pbkdf2(masterPassword.AsSpan(), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeySize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData);
            return JsonSerializer.Serialize(new EncryptedVaultFile
            {
                Iterations = Pbkdf2Iterations,
                Salt = Convert.ToBase64String(salt),
                Nonce = Convert.ToBase64String(nonce),
                Ciphertext = Convert.ToBase64String(ciphertext),
                Tag = Convert.ToBase64String(tag)
            }, JsonOptions);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static byte[] ProtectForCurrentWindowsUser(byte[] plaintext) => TransformWithDpapi(plaintext, protect: true);
    public static byte[] UnprotectForCurrentWindowsUser(byte[] ciphertext) => TransformWithDpapi(ciphertext, protect: false);

    public static List<VaultCredential> ParseChromeCsv(string csv)
    {
        var rows = ParseCsvRows(csv);
        if (rows.Count < 2)
            throw new InvalidDataException("O CSV não contém senhas para importar.");

        var headers = rows[0].Select((value, index) => (Name: value.Trim().TrimStart('\uFEFF').ToLowerInvariant(), Index: index))
            .ToDictionary(item => item.Name, item => item.Index, StringComparer.OrdinalIgnoreCase);
        int Find(params string[] names)
        {
            foreach (var name in names)
                if (headers.TryGetValue(name, out var index)) return index;
            return -1;
        }

        var urlIndex = Find("url", "origin");
        var usernameIndex = Find("username", "user name", "user_name");
        var passwordIndex = Find("password");
        var nameIndex = Find("name", "title");
        if (urlIndex < 0 || usernameIndex < 0 || passwordIndex < 0)
            throw new InvalidDataException("O CSV precisa ter as colunas url, username e password.");

        var credentials = new List<VaultCredential>();
        foreach (var row in rows.Skip(1))
        {
            string Value(int index) => index >= 0 && index < row.Count ? row[index].Trim() : "";
            var site = Value(urlIndex);
            var username = Value(usernameIndex);
            var password = Value(passwordIndex);
            if (!Uri.TryCreate(site, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || password.Length == 0)
                continue;
            credentials.Add(new VaultCredential { Site = uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath, Name = Value(nameIndex), Username = username, Password = password, UpdatedAt = DateTime.UtcNow });
        }
        return credentials;
    }

    private static List<List<string>> ParseCsvRows(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else field.Append(ch);
            }
            else if (ch == '"' && field.Length == 0) inQuotes = true;
            else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (ch is '\r' or '\n')
            {
                row.Add(field.ToString()); field.Clear();
                if (row.Any(value => value.Length > 0)) rows.Add(row);
                row = [];
                if (ch == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
            }
            else field.Append(ch);
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Any(value => value.Length > 0)) rows.Add(row);
        }
        return rows;
    }

    private static byte[] TransformWithDpapi(byte[] input, bool protect)
    {
        var inputBlob = new DataBlob { Length = input.Length, Data = Marshal.AllocHGlobal(input.Length) };
        DataBlob outputBlob = default;
        try
        {
            Marshal.Copy(input, 0, inputBlob.Data, input.Length);
            var succeeded = protect
                ? CryptProtectData(ref inputBlob, "Neura Play vault key", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out outputBlob)
                : CryptUnprotectData(ref inputBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out outputBlob);
            if (!succeeded)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "O Windows não conseguiu proteger a chave local do cofre.");
            var output = new byte[outputBlob.Length];
            Marshal.Copy(outputBlob.Data, output, 0, output.Length);
            return output;
        }
        finally
        {
            if (inputBlob.Data != IntPtr.Zero)
            {
                Marshal.Copy(new byte[inputBlob.Length], 0, inputBlob.Data, inputBlob.Length);
                Marshal.FreeHGlobal(inputBlob.Data);
            }
            if (outputBlob.Data != IntPtr.Zero)
            {
                Marshal.Copy(new byte[outputBlob.Length], 0, outputBlob.Data, outputBlob.Length);
                LocalFree(outputBlob.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Length;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string description, IntPtr optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
