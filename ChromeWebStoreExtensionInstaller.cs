using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ultra_browser;

internal sealed record PreparedChromeStoreExtension(
    string Id,
    string Name,
    string Version,
    int ManifestVersion,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> CompatibilityWarnings,
    string TemporaryDirectory);

internal static class ChromeWebStoreExtensionInstaller
{
    private const string UpdateEndpoint = "https://clients2.google.com/service/update2/crx";
    private const int MaximumCrxHeaderBytes = 256 * 1024;
    private static readonly byte[] SignatureContext = Encoding.ASCII.GetBytes("CRX3 SignedData\0");
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    public static bool TryGetExtensionId(string? value, out string extensionId)
    {
        extensionId = "";
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var candidate = value.Trim();
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            var isChromeStore = uri.Scheme == Uri.UriSchemeHttps &&
                (uri.Host.Equals("chromewebstore.google.com", StringComparison.OrdinalIgnoreCase) ||
                 uri.Host.Equals("chrome.google.com", StringComparison.OrdinalIgnoreCase));
            if (!isChromeStore)
                return false;

            candidate = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(IsValidExtensionId) ?? "";
        }

        if (!IsValidExtensionId(candidate))
            return false;

        extensionId = candidate.ToLowerInvariant();
        return true;
    }

    public static async Task<PreparedChromeStoreExtension> DownloadAndPrepareAsync(
        string storeLinkOrId,
        string browserVersion,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetExtensionId(storeLinkOrId, out var extensionId))
            throw new InvalidDataException("Cole o link HTTPS da extensão na Chrome Web Store ou o ID de 32 letras.");

        var temporaryRoot = Path.Combine(Path.GetTempPath(), "NeuraPlay-ExtensionImport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryRoot);
        var crxPath = Path.Combine(temporaryRoot, "download.crx");
        var zipPath = Path.Combine(temporaryRoot, "verified.zip");
        var extensionPath = Path.Combine(temporaryRoot, "extension");

        try
        {
            var safeVersion = NormalizeBrowserVersion(browserVersion);
            var extensionQuery = Uri.EscapeDataString($"id={extensionId}&installsource=ondemand&uc");
            var requestUri = $"{UpdateEndpoint}?response=redirect&prodversion={safeVersion}&acceptformat=crx3&x={extensionQuery}";
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.UserAgent.ParseAdd($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{safeVersion} Safari/537.36");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var local = new FileStream(crxPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                await remote.CopyToAsync(local, cancellationToken);

            var proof = await Task.Run(() => VerifyCrxAndCopyArchive(crxPath, zipPath, extensionId), cancellationToken);
            await Task.Run(() => ExtractZipSafely(zipPath, extensionPath), cancellationToken);
            var manifestPath = Path.Combine(extensionPath, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new InvalidDataException("O pacote baixado não contém manifest.json na pasta principal.");

            var json = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath, cancellationToken)) as JsonObject
                ?? throw new InvalidDataException("O manifest da extensão não é um objeto JSON válido.");
            if (!json.TryGetPropertyValue("manifest_version", out var manifestVersionNode) ||
                !int.TryParse(manifestVersionNode?.ToJsonString(), out var manifestVersion) ||
                manifestVersion is not (2 or 3))
                throw new InvalidDataException("A extensão usa uma versão de manifest que o Neura não reconhece.");

            var publicKey = Convert.ToBase64String(proof.PublicKey);
            if (json.TryGetPropertyValue("key", out var existingKeyNode) && existingKeyNode is not null)
            {
                var existingKey = existingKeyNode.GetValue<string>();
                if (!string.Equals(existingKey, publicKey, StringComparison.Ordinal))
                    throw new InvalidDataException("A chave pública no manifest não corresponde à assinatura do pacote da loja.");
            }
            else
            {
                json["key"] = publicKey;
                await File.WriteAllTextAsync(manifestPath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false), cancellationToken);
            }

            var name = json["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name))
                name = extensionId;
            var version = json["version"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(version))
                throw new InvalidDataException("O manifest não informa uma versão válida.");

            var permissions = ReadPermissions(json);
            var compatibilityWarnings = FindCompatibilityWarnings(json, permissions, manifestVersion);
            File.WriteAllText(Path.Combine(extensionPath, ".neura-cws-id"), extensionId, Encoding.ASCII);
            File.WriteAllText(Path.Combine(extensionPath, ".neura-cws-version"), version, Encoding.UTF8);

            return new PreparedChromeStoreExtension(extensionId, name, version, manifestVersion, permissions, compatibilityWarnings, extensionPath);
        }
        catch
        {
            TryDeleteDirectory(temporaryRoot);
            throw;
        }
        finally
        {
            TryDeleteFile(crxPath);
            TryDeleteFile(zipPath);
        }
    }

    public static void CleanupTemporary(PreparedChromeStoreExtension extension) => TryDeleteDirectory(Path.GetDirectoryName(extension.TemporaryDirectory) ?? "");

    public static string MoveToProfile(PreparedChromeStoreExtension extension, string profileDataDirectory)
    {
        var parent = Path.Combine(profileDataDirectory, "BrowserExtensions", "ChromeWebStore", extension.Id);
        Directory.CreateDirectory(parent);
        var destination = Path.Combine(parent, MakeSafeFolderName(extension.Version));
        if (Directory.Exists(destination))
            destination = Path.Combine(parent, MakeSafeFolderName(extension.Version) + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.Move(extension.TemporaryDirectory, destination);
        return destination;
    }

    public static void RemoveManagedCopy(string profileDataDirectory, string extensionId)
    {
        if (!IsValidExtensionId(extensionId))
            return;
        var parent = Path.GetFullPath(Path.Combine(profileDataDirectory, "BrowserExtensions", "ChromeWebStore", extensionId));
        var allowedRoot = Path.GetFullPath(Path.Combine(profileDataDirectory, "BrowserExtensions", "ChromeWebStore")) + Path.DirectorySeparatorChar;
        if (!parent.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(parent))
            return;

        foreach (var directory in Directory.EnumerateDirectories(parent))
        {
            var marker = Path.Combine(directory, ".neura-cws-id");
            try
            {
                if (File.Exists(marker) && string.Equals(File.ReadAllText(marker).Trim(), extensionId, StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        try { if (!Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static CrxProof VerifyCrxAndCopyArchive(string crxPath, string zipPath, string expectedId)
    {
        using var input = new FileStream(crxPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> fixedHeader = stackalloc byte[12];
        ReadExactly(input, fixedHeader);
        if (!fixedHeader[..4].SequenceEqual("Cr24"u8))
            throw new InvalidDataException("A resposta da loja não é um pacote CRX válido.");
        var formatVersion = BitConverter.ToUInt32(fixedHeader[4..8]);
        var headerLength = BitConverter.ToUInt32(fixedHeader[8..12]);
        if (formatVersion != 3)
            throw new InvalidDataException($"A loja retornou CRX v{formatVersion}; o importador seguro suporta CRX3.");
        if (headerLength is 0 or > MaximumCrxHeaderBytes || 12L + headerLength >= input.Length)
            throw new InvalidDataException("O cabeçalho do pacote CRX está inválido ou excede o tamanho esperado.");

        var headerBytes = new byte[headerLength];
        ReadExactly(input, headerBytes);
        var (signedHeaderData, proofs) = ParseCrxHeader(headerBytes);
        var signedCrxId = ParseSignedCrxId(signedHeaderData);
        if (!string.Equals(EncodeExtensionId(signedCrxId), expectedId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O ID assinado no pacote não corresponde ao link da Chrome Web Store.");

        var archiveOffset = 12L + headerLength;
        var digest = ComputeCrxSignatureDigest(input, archiveOffset, signedHeaderData);
        CrxProof? validProof = null;
        foreach (var proof in proofs)
        {
            if (!string.Equals(EncodeExtensionId(SHA256.HashData(proof.PublicKey).AsSpan(0, 16)), expectedId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (VerifyProof(proof, digest))
            {
                validProof = proof;
                break;
            }
        }
        if (validProof is null)
            throw new CryptographicException("Não foi possível validar a assinatura e a identidade desta extensão da loja.");

        input.Position = archiveOffset;
        using (var zip = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            input.CopyTo(zip);
        using var archive = ZipFile.OpenRead(zipPath);
        if (!archive.Entries.Any(entry => entry.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("O pacote assinado não contém um manifest.json na raiz.");
        return validProof;
    }

    private static (byte[] SignedHeaderData, List<CrxProof> Proofs) ParseCrxHeader(byte[] bytes)
    {
        byte[]? signedHeaderData = null;
        var proofs = new List<CrxProof>();
        foreach (var field in ParseProto(bytes))
        {
            if (field.WireType != 2 || field.Data is null)
                continue;
            if (field.Number == 10000)
                signedHeaderData = field.Data;
            else if (field.Number is 2 or 3)
            {
                var publicKey = ParseProto(field.Data).FirstOrDefault(item => item.Number == 1 && item.WireType == 2)?.Data;
                var signature = ParseProto(field.Data).FirstOrDefault(item => item.Number == 2 && item.WireType == 2)?.Data;
                if (publicKey is { Length: > 0 } && signature is { Length: > 0 })
                    proofs.Add(new CrxProof(publicKey, signature, field.Number == 2));
            }
        }
        return (signedHeaderData ?? throw new InvalidDataException("O CRX3 não contém dados assinados."), proofs);
    }

    private static byte[] ParseSignedCrxId(byte[] signedHeaderData)
    {
        var id = ParseProto(signedHeaderData).FirstOrDefault(item => item.Number == 1 && item.WireType == 2)?.Data;
        if (id is not { Length: 16 })
            throw new InvalidDataException("O CRX3 não contém um ID assinado válido.");
        return id;
    }

    private static byte[] ComputeCrxSignatureDigest(Stream input, long archiveOffset, byte[] signedHeaderData)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SignatureContext);
        Span<byte> length = stackalloc byte[4];
        BitConverter.TryWriteBytes(length, (uint)signedHeaderData.Length);
        hash.AppendData(length);
        hash.AppendData(signedHeaderData);
        input.Position = archiveOffset;
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            hash.AppendData(buffer, 0, read);
        return hash.GetHashAndReset();
    }

    private static bool VerifyProof(CrxProof proof, byte[] digest)
    {
        try
        {
            if (proof.IsRsa)
            {
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(proof.PublicKey, out var read);
                // Chromium's CRX3 verifier validates sha256_with_rsa proofs as
                // RSA_PKCS1_SHA256. Using PSS here rejects valid Web Store CRX3s.
                return read == proof.PublicKey.Length && rsa.VerifyHash(digest, proof.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(proof.PublicKey, out var ecdsaRead);
            return ecdsaRead == proof.PublicKey.Length && ecdsa.VerifyHash(digest, proof.Signature, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static List<ProtoField> ParseProto(ReadOnlySpan<byte> bytes)
    {
        var fields = new List<ProtoField>();
        var position = 0;
        while (position < bytes.Length)
        {
            var key = ReadVarint(bytes, ref position);
            var number = checked((int)(key >> 3));
            var wireType = checked((int)(key & 7));
            if (number <= 0)
                throw new InvalidDataException("O cabeçalho CRX contém um campo Protobuf inválido.");
            switch (wireType)
            {
                case 0:
                    _ = ReadVarint(bytes, ref position);
                    fields.Add(new ProtoField(number, wireType, null));
                    break;
                case 1:
                    EnsureRemaining(bytes, position, 8);
                    position += 8;
                    fields.Add(new ProtoField(number, wireType, null));
                    break;
                case 2:
                    var length = checked((int)ReadVarint(bytes, ref position));
                    EnsureRemaining(bytes, position, length);
                    fields.Add(new ProtoField(number, wireType, bytes.Slice(position, length).ToArray()));
                    position += length;
                    break;
                case 5:
                    EnsureRemaining(bytes, position, 4);
                    position += 4;
                    fields.Add(new ProtoField(number, wireType, null));
                    break;
                default:
                    throw new InvalidDataException("O cabeçalho CRX contém um formato Protobuf não suportado.");
            }
        }
        return fields;
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> bytes, ref int position)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            EnsureRemaining(bytes, position, 1);
            var current = bytes[position++];
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return value;
        }
        throw new InvalidDataException("O cabeçalho CRX contém um varint inválido.");
    }

    private static void EnsureRemaining(ReadOnlySpan<byte> bytes, int position, int count)
    {
        if (count < 0 || position < 0 || position > bytes.Length - count)
            throw new InvalidDataException("O cabeçalho CRX está truncado.");
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer[offset..]);
            if (read == 0)
                throw new EndOfStreamException("O pacote CRX terminou antes do esperado.");
            offset += read;
        }
    }

    private static void ExtractZipSafely(string zipPath, string destination)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var relative = entry.FullName.Replace('\\', '/');
            if (relative.StartsWith('/') || Path.IsPathRooted(relative) || relative.Split('/').Any(part => part is ".." or "."))
                throw new InvalidDataException("A extensão contém um caminho de arquivo inválido.");
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException("O pacote contém links simbólicos, que o instalador não aceita.");
            var target = Path.GetFullPath(Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Um arquivo da extensão tentaria sair da pasta de instalação.");
            if (relative.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            source.CopyTo(output);
        }
    }

    private static List<string> ReadPermissions(JsonObject manifest)
    {
        var permissions = new List<string>();
        foreach (var key in new[] { "permissions", "host_permissions", "optional_permissions", "optional_host_permissions" })
            if (manifest[key] is JsonArray values)
                foreach (var item in values)
                    if (item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) && !permissions.Contains(text, StringComparer.OrdinalIgnoreCase))
                        permissions.Add(text);
        return permissions;
    }

    private static List<string> FindCompatibilityWarnings(JsonObject manifest, List<string> permissions, int manifestVersion)
    {
        var warnings = new List<string>();
        var browserUiFeatures = new[] { "action", "browser_action", "page_action", "side_panel", "commands", "omnibox", "devtools_page", "chrome_url_overrides", "chrome_settings_overrides", "options_page", "options_ui" };
        var declaredUiFeatures = browserUiFeatures.Where(key => manifest.ContainsKey(key)).ToArray();
        if (declaredUiFeatures.Length > 0)
            warnings.Add("O manifest usa recursos de interface do Chrome (" + string.Join(", ", declaredUiFeatures) + "). O Neura não oferece toda a barra de extensões do Chrome; ícones, pop-ups ou painéis podem não abrir.");
        if (permissions.Contains("nativeMessaging", StringComparer.OrdinalIgnoreCase))
            warnings.Add("Pede nativeMessaging, que depende de um programa auxiliar instalado no Windows e pode não funcionar no Neura.");
        if (permissions.Contains("webRequestBlocking", StringComparer.OrdinalIgnoreCase))
            warnings.Add("Pede webRequestBlocking, API que pode estar indisponível ou limitada nesta versão do motor.");
        if (manifestVersion == 2)
            warnings.Add("Usa Manifest V2; o suporte varia entre versões do motor Chromium e pode ser removido em atualizações futuras.");
        return warnings;
    }

    private static string NormalizeBrowserVersion(string? version)
    {
        var first = (version ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var parts = first.Split('.');
        if (parts.Length < 2 || parts.Any(part => !part.All(char.IsAsciiDigit)))
            return "132.0.0.0";
        return string.Join('.', parts.Take(4));
    }

    private static string MakeSafeFolderName(string value)
    {
        var safe = new string(value.Where(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_').Take(64).ToArray());
        return string.IsNullOrWhiteSpace(safe) || safe is "." or ".." ? "extension" : safe;
    }

    private static bool IsValidExtensionId(string value) => value.Length == 32 && value.All(character => character is >= 'a' and <= 'p' or >= 'A' and <= 'P');

    private static string EncodeExtensionId(ReadOnlySpan<byte> idBytes)
    {
        if (idBytes.Length != 16)
            throw new InvalidDataException("O ID da extensão tem um tamanho inválido.");
        var result = new char[32];
        for (var index = 0; index < idBytes.Length; index++)
        {
            result[index * 2] = (char)('a' + (idBytes[index] >> 4));
            result[index * 2 + 1] = (char)('a' + (idBytes[index] & 0x0F));
        }
        return new string(result);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record CrxProof(byte[] PublicKey, byte[] Signature, bool IsRsa);
    private sealed record ProtoField(int Number, int WireType, byte[]? Data);
}
