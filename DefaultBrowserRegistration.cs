#nullable enable
using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ultra_browser;

internal static class DefaultBrowserRegistration
{
    private const string RegisteredName = "Neura Play";
    private const string CapabilitiesPath = @"Software\Neura\NeuraPlay\Capabilities";
    private const string ClientPath = @"Software\Clients\StartMenuInternet\NeuraPlay";
    private const string RegisteredApps = @"Software\RegisteredApplications";
    private const string OpenCommand = @"shell\open\command";

    public static void RegisterAndOpenSettings()
    {
        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            throw new InvalidOperationException("Não foi possível localizar o executável do Neura Play.");

        RegisterProgram(executablePath);

        var settingsUri = Environment.OSVersion.Version.Build >= 22000
            ? "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(RegisteredName)
            : "ms-settings:defaultapps";
        Process.Start(new ProcessStartInfo(settingsUri) { UseShellExecute = true });
    }

    public static string? GetStartupUrl()
    {
        foreach (var argument in Environment.GetCommandLineArgs().Skip(1))
        {
            if (Uri.TryCreate(argument, UriKind.Absolute, out var uri) &&
                (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
                return uri.AbsoluteUri;

            try
            {
                if (File.Exists(argument) && Path.GetExtension(argument) is var extension &&
                    (extension.Equals(".htm", StringComparison.OrdinalIgnoreCase) || extension.Equals(".html", StringComparison.OrdinalIgnoreCase)))
                    return new Uri(Path.GetFullPath(argument)).AbsoluteUri;
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (PathTooLongException) { }
        }

        return null;
    }

    public static void RegisterProgram(string executablePath)
    {
        if (!File.Exists(executablePath) || !string.Equals(Path.GetFileName(executablePath), "NeuraPlay.exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("O executável do navegador Neura Play não foi encontrado.", executablePath);
        var command = $"\"{executablePath}\" \"%1\"";
        var icon = $"\"{executablePath}\",0";

        using (var client = Registry.CurrentUser.CreateSubKey(ClientPath))
        {
            client.SetValue(null, RegisteredName);
            using var defaultIcon = client.CreateSubKey("DefaultIcon");
            defaultIcon.SetValue(null, icon);
            using var open = client.CreateSubKey(OpenCommand);
            open.SetValue(null, $"\"{executablePath}\"");
        }

        using (var urlProgram = Registry.CurrentUser.CreateSubKey(@"Software\Classes\NeuraPlayURL"))
        {
            urlProgram.SetValue(null, "Neura Play URL", RegistryValueKind.String);
            urlProgram.SetValue("URL Protocol", "", RegistryValueKind.String);
            using var defaultIcon = urlProgram.CreateSubKey("DefaultIcon");
            defaultIcon.SetValue(null, icon, RegistryValueKind.String);
            using var openCommand = urlProgram.CreateSubKey(OpenCommand);
            openCommand.SetValue(null, command, RegistryValueKind.String);
            urlProgram.DeleteSubKey("shellopencommand", throwOnMissingSubKey: false);
        }

        using (var htmlProgram = Registry.CurrentUser.CreateSubKey(@"Software\Classes\NeuraPlayHTML"))
        {
            htmlProgram.SetValue(null, "Neura Play HTML Document", RegistryValueKind.String);
            using var defaultIcon = htmlProgram.CreateSubKey("DefaultIcon");
            defaultIcon.SetValue(null, icon, RegistryValueKind.String);
            using var openCommand = htmlProgram.CreateSubKey(OpenCommand);
            openCommand.SetValue(null, command, RegistryValueKind.String);
            htmlProgram.DeleteSubKey("shellopencommand", throwOnMissingSubKey: false);
        }

        using (var capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesPath))
        {
            capabilities.SetValue("ApplicationName", RegisteredName, RegistryValueKind.String);
            capabilities.SetValue("ApplicationIcon", icon, RegistryValueKind.String);
            capabilities.SetValue("ApplicationDescription", "Neura Play é um navegador para Windows com abas, perfis e ferramentas para jogos.", RegistryValueKind.String);
            using var startMenu = capabilities.CreateSubKey("Startmenu");
            startMenu.SetValue("StartMenuInternet", "NeuraPlay");
            using var urlAssociations = capabilities.CreateSubKey("URLAssociations");
            urlAssociations.SetValue("http", "NeuraPlayURL", RegistryValueKind.String);
            urlAssociations.SetValue("https", "NeuraPlayURL", RegistryValueKind.String);
            using var fileAssociations = capabilities.CreateSubKey("FileAssociations");
            fileAssociations.SetValue(".htm", "NeuraPlayHTML", RegistryValueKind.String);
            fileAssociations.SetValue(".html", "NeuraPlayHTML", RegistryValueKind.String);
        }

        using var registeredApplications = Registry.CurrentUser.CreateSubKey(RegisteredApps);
        registeredApplications.SetValue(RegisteredName, CapabilitiesPath, RegistryValueKind.String);
        NotifyWindows();
    }

    public static void UnregisterProgram(string executablePath)
    {
        using var icon = Registry.CurrentUser.OpenSubKey(@"Software\Classes\NeuraPlayURL\DefaultIcon");
        if (!string.Equals(icon?.GetValue(null) as string, $"\"{executablePath}\",0", StringComparison.OrdinalIgnoreCase))
            return;
        using var apps = Registry.CurrentUser.OpenSubKey(RegisteredApps, writable: true);
        if (string.Equals(apps?.GetValue(RegisteredName) as string, CapabilitiesPath, StringComparison.OrdinalIgnoreCase))
            apps!.DeleteValue(RegisteredName, throwOnMissingValue: false);
        foreach (var key in new[] { ClientPath, CapabilitiesPath, @"Software\Classes\NeuraPlayHTML", @"Software\Classes\NeuraPlayURL" })
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        NotifyWindows();
    }

    private static void NotifyWindows() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
