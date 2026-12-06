using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using ultra_browser;

var temp = Path.Combine(Path.GetTempPath(), "NeuraPlay-VaultSmoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    if (!AdBlockRules.ShouldBlock("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js") ||
        !AdBlockRules.ShouldBlock("https://ads.doubleclick.net/pagead/ads?slot=1") ||
        AdBlockRules.ShouldBlock("https://notdoubleclick.net/content.js") ||
        AdBlockRules.ShouldBlock("https://doubleclick.net.example.org/content.js") ||
        AdBlockRules.ShouldBlock("https://www.crazygames.com/game/example"))
        throw new Exception("Bloqueio de anúncios falhou ao validar domínios conhecidos e limites de hostname.");

    if (AdBlockRules.FindAllowedSite("https://play.example.com/game", ["example.com"]) != "example.com" ||
        AdBlockRules.FindAllowedSite("https://example.com", ["example.com"]) != "example.com" ||
        AdBlockRules.FindAllowedSite("https://notexample.com", ["example.com"]) is not null ||
        AdBlockRules.FindAllowedSite("https://example.com.attacker.test", ["example.com"]) is not null ||
        AdBlockRules.FindAllowedSite("data:text/html,hello", ["example.com"]) is not null ||
        !AdBlockRules.IsHostnameWithin("sub.play.example.com", "example.com") ||
        AdBlockRules.IsHostnameWithin("example.com.attacker.test", "example.com"))
        throw new Exception("A exceção do bloqueador por site falhou ao validar hostname, subdomínio ou limites.");

    var master = "Smoke-Test Master Password 2026!";
    var payload = new CloudVaultPayload
    {
        DeviceId = Guid.NewGuid().ToString("N"),
        Favorites = [new FavoriteEntry { Url = "https://example.com/play", Title = "Jogo" }],
        Passwords = [new VaultCredential { Site = "https://accounts.example.com/", Name = "Teste", Username = "gabri", Password = "valor-ultra-secreto" }]
    };
    var vaultPath = Path.Combine(temp, "device.npvault");
    var timer = Stopwatch.StartNew();
    await CloudVaultStore.SaveAsync(vaultPath, payload, master);
    var encryptionMs = timer.ElapsedMilliseconds;
    var serialized = await File.ReadAllTextAsync(vaultPath);
    if (serialized.Contains("valor-ultra-secreto", StringComparison.Ordinal) || serialized.Contains("gabri", StringComparison.Ordinal))
        throw new Exception("O arquivo criptografado revelou conteúdo em texto legível.");
    timer.Restart();
    var restored = await CloudVaultStore.LoadAsync(vaultPath, master);
    var decryptionMs = timer.ElapsedMilliseconds;
    if (restored.Favorites.Count != 1 || restored.Favorites[0].Url != payload.Favorites[0].Url || restored.Passwords.Single().Password != "valor-ultra-secreto")
        throw new Exception("Round-trip AES-GCM não preservou os dados.");
    var rejectedWrongPassword = false;
    try { await CloudVaultStore.LoadAsync(vaultPath, "senha errada"); }
    catch (CryptographicException) { rejectedWrongPassword = true; }
    if (!rejectedWrongPassword) throw new Exception("O cofre aceitou uma senha mestra incorreta.");

    const string csv = "name,url,username,password\r\n\"Site, One\",https://example.com/login,\"user,one\",\"pass\"\"word\"\r\n";
    var imported = CloudVaultStore.ParseChromeCsv(csv);
    if (imported.Count != 1 || imported[0].Name != "Site, One" || imported[0].Username != "user,one" || imported[0].Password != "pass\"word")
        throw new Exception("Parser CSV falhou com campos entre aspas.");

    var removedAt = DateTime.UtcNow;
    var staleFavorite = new FavoriteEntry { Url = "https://example.com/old", AddedAt = removedAt.AddMinutes(-1) };
    var staleCredential = new VaultCredential { Site = "https://accounts.example.com/", Username = "gabri", Password = "old", UpdatedAt = removedAt.AddMinutes(-1) };
    var removedMerge = CloudVaultStore.MergePayloads("device-b", [
        new CloudVaultPayload { Favorites = [staleFavorite], Passwords = [staleCredential] },
        new CloudVaultPayload
        {
            DeletedFavorites = [new VaultTombstone { Key = staleFavorite.Url, RemovedAt = removedAt }],
            DeletedPasswords = [new VaultTombstone { Key = "https://accounts.example.com/\0gabri", RemovedAt = removedAt }]
        }
    ]);
    if (removedMerge.Favorites.Count != 0 || removedMerge.Passwords.Count != 0)
        throw new Exception("A remoção não prevaleceu sobre uma cópia antiga do outro PC.");
    var readdedMerge = CloudVaultStore.MergePayloads("device-a", [removedMerge,
        new CloudVaultPayload
        {
            Favorites = [new FavoriteEntry { Url = staleFavorite.Url, AddedAt = removedAt.AddSeconds(1) }],
            Passwords = [new VaultCredential { Site = staleCredential.Site, Username = staleCredential.Username, Password = "new", UpdatedAt = removedAt.AddSeconds(1) }]
        }
    ]);
    if (readdedMerge.Favorites.Count != 1 || readdedMerge.Passwords.Single().Password != "new")
        throw new Exception("Regravar depois de remover não restaurou o item.");

    var pcAPath = Path.Combine(temp, "NeuraPlay-pc-a.npvault");
    var pcBPath = Path.Combine(temp, "NeuraPlay-pc-b.npvault");
    await CloudVaultStore.SaveAsync(pcAPath, new CloudVaultPayload
    {
        DeviceId = "pc-a",
        Favorites = [new FavoriteEntry { Url = "https://a.example/", AddedAt = DateTime.UtcNow }],
        Passwords = [new VaultCredential { Site = "https://a.example/", Username = "a", Password = "secret-a" }]
    }, master);
    await CloudVaultStore.SaveAsync(pcBPath, new CloudVaultPayload
    {
        DeviceId = "pc-b",
        Favorites = [new FavoriteEntry { Url = "https://b.example/", AddedAt = DateTime.UtcNow }],
        Passwords = [new VaultCredential { Site = "https://b.example/", Username = "b", Password = "secret-b" }]
    }, master);
    var mergedOnPcB = CloudVaultStore.MergePayloads("pc-b", [
        await CloudVaultStore.LoadAsync(pcAPath, master),
        await CloudVaultStore.LoadAsync(pcBPath, master)
    ]);
    await CloudVaultStore.SaveAsync(pcBPath, mergedOnPcB, master);
    var mergedOnPcA = CloudVaultStore.MergePayloads("pc-a", [
        await CloudVaultStore.LoadAsync(pcAPath, master),
        await CloudVaultStore.LoadAsync(pcBPath, master)
    ]);
    await CloudVaultStore.SaveAsync(pcAPath, mergedOnPcA, master);
    var finalA = await CloudVaultStore.LoadAsync(pcAPath, master);
    var finalB = await CloudVaultStore.LoadAsync(pcBPath, master);
    if (finalA.Favorites.Count != 2 || finalB.Favorites.Count != 2 || finalA.Passwords.Count != 2 || finalB.Passwords.Count != 2)
        throw new Exception("A mesclagem manual dos backups de dois PCs não preservou os dados.");

    var backupMaster = "Backup Master Password 2026!";
    var localMaster = "Local Profile Master Password 2026!";
    var manualBackupPath = Path.Combine(temp, "manual-backup.npvault");
    var localProfilePath = Path.Combine(temp, "local-profile.npvault");
    await CloudVaultStore.SaveAsync(manualBackupPath, new CloudVaultPayload
    {
        Favorites = [new FavoriteEntry { Url = "https://backup.example/", Title = "Backup" }],
        Passwords = [new VaultCredential { Site = "https://backup.example/", Username = "backup-user", Password = "backup-secret" }]
    }, backupMaster);
    await CloudVaultStore.SaveAsync(localProfilePath, new CloudVaultPayload
    {
        Favorites = [new FavoriteEntry { Url = "https://local.example/", Title = "Local" }],
        Passwords = [new VaultCredential { Site = "https://local.example/", Username = "local-user", Password = "local-secret" }]
    }, localMaster);
    var importedBackup = await CloudVaultStore.LoadAsync(manualBackupPath, backupMaster);
    var localProfile = await CloudVaultStore.LoadAsync(localProfilePath, localMaster);
    var restoredMerge = CloudVaultStore.MergePayloads("restored-profile", [localProfile, importedBackup]);
    await CloudVaultStore.SaveAsync(localProfilePath, restoredMerge, localMaster);
    var restoredLocal = await CloudVaultStore.LoadAsync(localProfilePath, localMaster);
    if (restoredLocal.Favorites.Count != 2 || restoredLocal.Passwords.Count != 2 ||
        restoredLocal.Passwords.All(item => item.Password != "backup-secret") ||
        restoredLocal.Passwords.All(item => item.Password != "local-secret"))
        throw new Exception("Restaurar backup não mesclou dados quando as senhas mestras eram diferentes.");

    var secret = System.Text.Encoding.UTF8.GetBytes("chave-local");
    var protectedBytes = CloudVaultStore.ProtectForCurrentWindowsUser(secret);
    var unprotectedBytes = CloudVaultStore.UnprotectForCurrentWindowsUser(protectedBytes);
    if (!secret.SequenceEqual(unprotectedBytes)) throw new Exception("Proteção DPAPI do Windows falhou.");
    CryptographicOperations.ZeroMemory(secret);
    CryptographicOperations.ZeroMemory(protectedBytes);
    CryptographicOperations.ZeroMemory(unprotectedBytes);

    Console.WriteLine(JsonSerializer.Serialize(new
    {
        result = "PASS",
        encryptionMs,
        decryptionMs,
        bytes = new FileInfo(vaultPath).Length,
        aesRoundTrip = true,
        wrongPasswordRejected = true,
        noPlaintextSecrets = true,
        chromeCsvQuotedFields = true,
        crossDeviceMergeAndDeletion = true,
        manualBackupFileMerge = true,
        manualBackupRestoreWithDifferentPasswords = true,
        windowsDpapiRoundTrip = true,
        siteExceptionHostnameBoundaries = true
    }));
}
finally
{
    try { Directory.Delete(temp, recursive: true); } catch { }
}
