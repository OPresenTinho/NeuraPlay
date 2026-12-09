using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ultra_browser;

internal static class DefaultBrowserRegistration
{
    private const string RegisteredName = "Neura Play";
    private const string CapabilitiesPath = @"Software\Neura\NeuraPlay\Capabilities";

    public static void RegisterAndOpenSettings()
    {
        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            throw new InvalidOperationException("Não foi possível localizar o executável do Neura Play.");

        RegisterProgram(executablePath);
        try { SHChangeNotify(0x08000000, 0x1003, IntPtr.Zero, IntPtr.Zero); }
        catch (DllNotFoundException) { }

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

    private static void RegisterProgram(string executablePath)
    {
        var command = $"\"{executablePath}\" \"%1\"";
        var icon = $"\"{executablePath}\",0";

        using (var urlProgram = Registry.CurrentUser.CreateSubKey(@"Software\Classes\NeuraPlayURL"))
        {
            urlProgram.SetValue(null, "Neura Play URL", RegistryValueKind.String);
            urlProgram.SetValue("URL Protocol", "", RegistryValueKind.String);
            using var defaultIcon = urlProgram.CreateSubKey("DefaultIcon");
            defaultIcon.SetValue(null, icon, RegistryValueKind.String);
            using var openCommand = urlProgram.CreateSubKey(@"shellopencommand");
            openCommand.SetValue(null, command, RegistryValueKind.String);
        }

        using (var htmlProgram = Registry.CurrentUser.CreateSubKey(@"Software\Classes\NeuraPlayHTML"))
        {
            htmlProgram.SetValue(null, "Neura Play HTML Document", RegistryValueKind.String);
            using var defaultIcon = htmlProgram.CreateSubKey("DefaultIcon");
            defaultIcon.SetValue(null, icon, RegistryValueKind.String);
            using var openCommand = htmlProgram.CreateSubKey(@"shellopencommand");
            openCommand.SetValue(null, command, RegistryValueKind.String);
        }

        using (var capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesPath))
        {
            capabilities.SetValue("ApplicationName", RegisteredName, RegistryValueKind.String);
            capabilities.SetValue("ApplicationDescription", "Neura Play é um navegador para Windows com abas, perfis e ferramentas para jogos.", RegistryValueKind.String);
            using var urlAssociations = capabilities.CreateSubKey("URLAssociations");
            urlAssociations.SetValue("http", "NeuraPlayURL", RegistryValueKind.String);
            urlAssociations.SetValue("https", "NeuraPlayURL", RegistryValueKind.String);
            using var fileAssociations = capabilities.CreateSubKey("FileAssociations");
            fileAssociations.SetValue(".htm", "NeuraPlayHTML", RegistryValueKind.String);
            fileAssociations.SetValue(".html", "NeuraPlayHTML", RegistryValueKind.String);
        }

        using var registeredApplications = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        registeredApplications.SetValue(RegisteredName, CapabilitiesPath, RegistryValueKind.String);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
