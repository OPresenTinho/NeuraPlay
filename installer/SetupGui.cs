using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class SetupEntry
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--smoke-test", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (args.Length < 2) return 10;
                PackageInstaller.ExtractPayload(Path.GetFullPath(args[1]), null);
                return 0;
            }
            catch { return 11; }
        }

        if (args.Length > 0 && string.Equals(args[0], "--update", StringComparison.OrdinalIgnoreCase))
            return PackageInstaller.ApplyUpdate(args);

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && string.Equals(args[0], "--uninstall", StringComparison.OrdinalIgnoreCase))
            Application.Run(new UninstallForm());
        else
            Application.Run(new InstallerForm());
        return 0;
    }
}

internal static class PackageInstaller
{
    public static int ApplyUpdate(string[] args)
    {
        try
        {
            string installDirectory = GetArgument(args, "--install-dir");
            string waitPidText = GetArgument(args, "--wait-pid");
            if (!int.TryParse(waitPidText, out int waitPid) || waitPid <= 0)
                throw new InvalidDataException("Não foi possível identificar o Neura Play que solicitou a atualização.");

            string registered = RegisteredInstallDirectory;
            if (!Directory.Exists(registered) || !PathsEqual(registered, installDirectory))
                throw new InvalidDataException("A atualização não corresponde à pasta registrada do Neura Play.");

            try
            {
                using (Process previous = Process.GetProcessById(waitPid))
                    if (!previous.WaitForExit(120000))
                        throw new TimeoutException("O Neura Play ainda está fechando. Feche o navegador e tente atualizar novamente.");
            }
            catch (ArgumentException) { }

            foreach (Process process in Process.GetProcessesByName("NeuraPlay"))
            {
                using (process)
                    if (process.Id != waitPid)
                        throw new InvalidOperationException("Feche todas as janelas do Neura Play antes de atualizar.");
            }

            ExtractPayload(registered, null);
            string appPath = Path.Combine(registered, "NeuraPlay.dll");
            Version appVersion = System.Reflection.AssemblyName.GetAssemblyName(appPath).Version ?? new Version(0, 0);
            Version setupVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
            if (appVersion != setupVersion)
                throw new InvalidDataException("A versão do navegador não corresponde à versão deste atualizador.");

            string setupCopy = Path.Combine(registered, "NeuraPlay-Setup.exe");
            if (!PathsEqual(Application.ExecutablePath, setupCopy))
                File.Copy(Application.ExecutablePath, setupCopy, true);
            RegisterUninstall(registered, setupCopy);

            if (Array.Exists(args, value => string.Equals(value, "--launch", StringComparison.OrdinalIgnoreCase)))
                Process.Start(Path.Combine(registered, "NeuraPlay.exe"));
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show("Não foi possível concluir a atualização do Neura Play. Seus dados pessoais continuam preservados.\n\n" + error.Message,
                "Atualização do Neura Play", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static string GetArgument(string[] args, string name)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        throw new ArgumentException("Parâmetro ausente: " + name);
    }

    private static bool PathsEqual(string first, string second)
    {
        return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);
    }

    public static void ExtractPayload(string destination, Action<int> report)
    {
        string fullDestination = Path.GetFullPath(destination);
        string prefix = fullDestination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullDestination);
        Assembly assembly = Assembly.GetExecutingAssembly();
        using (Stream resource = assembly.GetManifestResourceStream("NeuraPlayPayload"))
        {
            if (resource == null) throw new InvalidDataException("O pacote de arquivos do Neura Play não está no Setup.");
            using (ZipArchive archive = new ZipArchive(resource, ZipArchiveMode.Read))
            {
                int total = Math.Max(1, archive.Entries.Count);
                int index = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                    string target = Path.GetFullPath(Path.Combine(fullDestination, relative));
                    if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("O pacote contém um caminho inválido.");
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                        Directory.CreateDirectory(target);
                    else
                    {
                        string parent = Path.GetDirectoryName(target);
                        if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                        using (Stream source = entry.Open())
                        using (FileStream output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                            source.CopyTo(output);
                    }
                    index++;
                    if (report != null) report((int)(index * 90.0 / total));
                }
            }
        }
        string exe = Path.Combine(fullDestination, "NeuraPlay.exe");
        string runtime = Path.Combine(fullDestination, "NeuraPlay.runtimeconfig.json");
        if (!File.Exists(exe) || !File.Exists(runtime))
            throw new InvalidDataException("O pacote extraído não contém os arquivos principais do navegador.");
    }

    public static bool HasDesktopRuntime()
    {
        string[] locations = new string[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe")
        };
        foreach (string dotnet in locations)
        {
            if (!File.Exists(dotnet)) continue;
            try
            {
                ProcessStartInfo info = new ProcessStartInfo(dotnet, "--list-runtimes");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.WindowStyle = ProcessWindowStyle.Hidden;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                using (Process process = Process.Start(info))
                {
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(5000);
                    if (output.IndexOf("Microsoft.WindowsDesktop.App 8.", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }
        }
        return false;
    }

    public static bool HasWebView2Runtime()
    {
        string[] roots = new string[] {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        foreach (string root in roots)
        {
            string folder = Path.Combine(root, "Microsoft", "EdgeWebView", "Application");
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (string version in Directory.GetDirectories(folder))
                    if (File.Exists(Path.Combine(version, "msedgewebview2.exe"))) return true;
            }
            catch { }
        }
        try
        {
            RegistryKey[] hives = new RegistryKey[] {
                Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients"),
                Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients"),
                Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients")
            };
            foreach (RegistryKey hive in hives)
            {
                if (hive == null) continue;
                using (hive)
                    foreach (string name in hive.GetSubKeyNames())
                        using (RegistryKey client = hive.OpenSubKey(name))
                            if (client != null && Convert.ToString(client.GetValue("name")).IndexOf("WebView2", StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
            }
        }
        catch { }
        return false;
    }

    public static void CreateShortcut(string path, string target, string workingDirectory)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) throw new InvalidOperationException("O Windows não disponibilizou a criação de atalhos.");
        object shell = Activator.CreateInstance(shellType);
        object shortcut = null;
        try
        {
            dynamic automation = shell;
            shortcut = automation.CreateShortcut(path);
            dynamic link = shortcut;
            link.TargetPath = target;
            link.WorkingDirectory = workingDirectory;
            link.IconLocation = target + ",0";
            link.Description = "Neura Play — navegador para jogos e navegação";
            link.Save();
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    public static string InstallDirectory
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "NeuraPlay"); }
    }

    public static string RegisteredInstallDirectory
    {
        get
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\NeuraPlay"))
                    if (key != null)
                    {
                        string value = Convert.ToString(key.GetValue("InstallLocation"));
                        if (!string.IsNullOrWhiteSpace(value)) return Path.GetFullPath(value);
                    }
            }
            catch { }
            return InstallDirectory;
        }
    }

    public static string StartMenuDirectory
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs", "Neura Play"); }
    }

    public static void RegisterUninstall(string installDirectory, string setupExe)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\NeuraPlay"))
        {
            key.SetValue("DisplayName", "Neura Play", RegistryValueKind.String);
            Version version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0);
            key.SetValue("DisplayVersion", version.ToString(3), RegistryValueKind.String);
            key.SetValue("Publisher", "Neura", RegistryValueKind.String);
            key.SetValue("InstallLocation", installDirectory, RegistryValueKind.String);
            key.SetValue("DisplayIcon", Path.Combine(installDirectory, "NeuraPlay.exe"), RegistryValueKind.String);
            key.SetValue("UninstallString", "\"" + setupExe + "\" --uninstall", RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    public static void RemoveUninstall()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\NeuraPlay", false);
    }
}

internal static class InstallerBrand
{
    private static Stream logoStream;
    private static Bitmap logoBitmap;

    public static Icon CreateIcon()
    {
        Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        return icon ?? SystemIcons.Application;
    }

    public static Bitmap CreateLogoBitmap()
    {
        if (logoBitmap != null) return logoBitmap;
        logoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NeuraPlayLogoPng");
        if (logoStream == null) return CreateIcon().ToBitmap();
        using (Image source = Image.FromStream(logoStream))
            logoBitmap = new Bitmap(source);
        return logoBitmap;
    }
}

internal sealed class InstallerForm : Form
{
    private static readonly Color Canvas = Color.FromArgb(7, 16, 29);
    private static readonly Color Surface = Color.FromArgb(12, 28, 48);
    private static readonly Color Surface2 = Color.FromArgb(17, 38, 63);
    private static readonly Color Accent = Color.FromArgb(38, 137, 255);
    private static readonly Color Cyan = Color.FromArgb(86, 211, 255);
    private static readonly Color TextMain = Color.FromArgb(238, 245, 253);
    private static readonly Color TextSoft = Color.FromArgb(154, 178, 202);
    private readonly TextBox pathBox;
    private readonly CheckBox desktopShortcut;
    private readonly CheckBox openAfterInstall;
    private readonly Label runtimeValue;
    private readonly Label webViewValue;
    private readonly Label statusLabel;
    private readonly SmoothProgressBar progress;
    private readonly Button installButton;
    private readonly Panel welcomePage;
    private readonly Panel completePage;
    private readonly BackgroundWorker worker;
    private SuccessGlyph successGlyph;
    private string installPath = PackageInstaller.InstallDirectory;

    public InstallerForm()
    {
        Text = "Instalador do Neura Play";
        ClientSize = new Size(900, 590);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Canvas;
        ForeColor = TextMain;
        Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);
        ShowInTaskbar = true;
        Icon = InstallerBrand.CreateIcon();
        DoubleBuffered = true;

        Panel titleBar = BuildTitleBar();
        Panel brand = BuildBrandPanel();
        Panel content = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        Controls.Add(content);
        Controls.Add(brand);
        Controls.Add(titleBar);

        welcomePage = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        completePage = new Panel { Dock = DockStyle.Fill, BackColor = Canvas, Visible = false };
        content.Controls.Add(completePage);
        content.Controls.Add(welcomePage);

        AddLabel(welcomePage, "Instalar Neura Play", 26, FontStyle.Bold, TextMain, 34, 30, 580, 40);
        AddLabel(welcomePage, "Use backups criptografados para levar favoritos e senhas entre PCs.", 10, FontStyle.Regular, TextSoft, 36, 75, 565, 24);
        AddLine(welcomePage, 36, 111, 570);

        AddLabel(welcomePage, "LOCAL DE INSTALAÇÃO", 8, FontStyle.Bold, TextSoft, 38, 132, 250, 20);
        pathBox = new TextBox
        {
            Text = installPath,
            Location = new Point(38, 158),
            Size = new Size(425, 36),
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Surface,
            ForeColor = TextMain,
            Font = new Font("Segoe UI", 9.0f),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        welcomePage.Controls.Add(pathBox);
        Button browse = MakeButton("Escolher pasta", false);
        browse.Location = new Point(474, 157);
        browse.Size = new Size(126, 37);
        browse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        browse.Click += Browse_Click;
        welcomePage.Controls.Add(browse);

        Panel privacyCard = new RoundedCard { Location = new Point(38, 211), Size = new Size(562, 47), BackColor = Surface, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        Label shield = AddLabel(privacyCard, "✓", 16, FontStyle.Bold, Cyan, 13, 12, 25, 24);
        AddLabel(privacyCard, "Instalação por usuário, sem pedir privilégios de administrador.", 9, FontStyle.Regular, TextMain, 43, 12, 500, 24);
        welcomePage.Controls.Add(privacyCard);

        AddLabel(welcomePage, "REQUISITOS DO NAVEGADOR", 8, FontStyle.Bold, TextSoft, 38, 276, 300, 20);
        Panel requirements = new RoundedCard { Location = new Point(38, 301), Size = new Size(562, 103), BackColor = Surface, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        AddStatusRow(requirements, "Windows 10/11 · 64 bits", "Compatível", true, 0);
        bool hasDotnet = PackageInstaller.HasDesktopRuntime();
        bool hasWebView = PackageInstaller.HasWebView2Runtime();
        AddStatusRow(requirements, ".NET 8 Desktop Runtime", hasDotnet ? "Encontrado" : "Precisa instalar", hasDotnet, 1);
        AddStatusRow(requirements, "Microsoft Edge WebView2", hasWebView ? "Encontrado" : "Precisa instalar", hasWebView, 2);
        runtimeValue = requirements.Controls[5] as Label;
        webViewValue = requirements.Controls[8] as Label;
        welcomePage.Controls.Add(requirements);

        desktopShortcut = new CheckBox { Text = "Criar atalho na Área de Trabalho", Checked = true, AutoSize = true, Location = new Point(39, 412), ForeColor = TextSoft, BackColor = Canvas, Font = new Font("Segoe UI", 9.0f) };
        openAfterInstall = new CheckBox { Text = "Abrir o Neura Play ao concluir", Checked = false, AutoSize = true, Location = new Point(39, 436), ForeColor = TextSoft, BackColor = Canvas, Font = new Font("Segoe UI", 9.0f) };
        welcomePage.Controls.Add(desktopShortcut);
        welcomePage.Controls.Add(openAfterInstall);

        statusLabel = AddLabel(welcomePage, "Pronto para instalar no seu perfil do Windows.", 8, FontStyle.Regular, TextSoft, 39, 461, 400, 20);
        progress = new SmoothProgressBar { Location = new Point(39, 483), Size = new Size(560, 8), Value = 0, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        welcomePage.Controls.Add(progress);

        Button cancel = MakeButton("Cancelar", false);
        cancel.Location = new Point(338, 497);
        cancel.Size = new Size(105, 40);
        cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        cancel.Click += delegate { Close(); };
        installButton = MakeButton("Instalar Neura Play", true);
        installButton.Location = new Point(451, 497);
        installButton.Size = new Size(149, 40);
        installButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        installButton.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
        installButton.Click += Install_Click;
        welcomePage.Controls.Add(cancel);
        welcomePage.Controls.Add(installButton);

        BuildCompletePage();
        worker = new BackgroundWorker { WorkerReportsProgress = true };
        worker.DoWork += Worker_DoWork;
        worker.ProgressChanged += delegate(object sender, ProgressChangedEventArgs e) { progress.Value = Math.Max(0, Math.Min(100, e.ProgressPercentage)); statusLabel.Text = "Instalando arquivos do navegador… " + e.ProgressPercentage + "%"; };
        worker.RunWorkerCompleted += Worker_Completed;
        RefreshRequirementAction();
        System.Windows.Forms.Timer fade = new System.Windows.Forms.Timer { Interval = 15 };
        int fadeFrame = 0;
        fade.Tick += delegate
        {
            fadeFrame++;
            Opacity = Math.Min(1.0, fadeFrame / 12.0);
            if (fadeFrame >= 12) fade.Stop();
        };
        Shown += delegate { ActiveControl = null; fade.Start(); };
        FormClosed += delegate { fade.Stop(); fade.Dispose(); };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000;
            return cp;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width > 0 && Height > 0)
        {
            using (GraphicsPath path = GraphicsUtil.RoundedRectangle(new Rectangle(0, 0, Width, Height), 12))
                Region = new Region(path);
        }
    }

    private Panel BuildTitleBar()
    {
        Panel bar = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = Color.FromArgb(5, 13, 24) };
        PictureBox icon = new PictureBox { Size = new Size(22, 22), Location = new Point(15, 10), SizeMode = PictureBoxSizeMode.StretchImage, Image = InstallerBrand.CreateLogoBitmap() };
        Label title = new Label { Text = "NEURA PLAY  |  INSTALADOR", AutoSize = true, Location = new Point(45, 13), ForeColor = TextSoft, Font = new Font("Segoe UI", 8.0f, FontStyle.Bold) };
        Button close = new Button { Text = "×", Location = new Point(858, 0), Size = new Size(42, 42), FlatStyle = FlatStyle.Flat, ForeColor = TextSoft, BackColor = Color.Transparent, Font = new Font("Segoe UI", 17.0f) };
        close.FlatAppearance.BorderSize = 0;
        close.FlatAppearance.MouseOverBackColor = Color.FromArgb(190, 50, 70);
        close.Click += delegate { Close(); };
        Button minimize = new Button { Text = "—", Location = new Point(816, 0), Size = new Size(42, 42), FlatStyle = FlatStyle.Flat, ForeColor = TextSoft, BackColor = Color.Transparent, Font = new Font("Segoe UI", 11.0f) };
        minimize.FlatAppearance.BorderSize = 0;
        minimize.FlatAppearance.MouseOverBackColor = Surface2;
        minimize.Click += delegate { WindowState = FormWindowState.Minimized; };
        bar.Controls.Add(icon);
        bar.Controls.Add(title);
        bar.Controls.Add(minimize);
        bar.Controls.Add(close);
        bar.MouseDown += DragWindow;
        title.MouseDown += DragWindow;
        return bar;
    }

    private Panel BuildBrandPanel()
    {
        BrandPanel panel = new BrandPanel { Dock = DockStyle.Left, Width = 245 };
        Label brand = AddLabel(panel, "NEURA", 23, FontStyle.Bold, TextMain, 28, 30, 185, 36);
        AddLabel(panel, "PLAY BROWSER", 8, FontStyle.Bold, Cyan, 30, 67, 180, 20);
        Panel line = new Panel { Location = new Point(29, 105), Size = new Size(185, 1), BackColor = Color.FromArgb(52, 103, 156) };
        panel.Controls.Add(line);
        Label rhythm = AddLabel(panel, "NAVEGADOR\nPARA O SEU RITMO", 14, FontStyle.Bold, TextMain, 29, 133, 205, 58);
        rhythm.AutoEllipsis = false;
        AddLabel(panel, "Jogue, navegue e mantenha\nsuas páginas por perto.", 9, FontStyle.Regular, Color.FromArgb(174, 197, 220), 30, 208, 187, 46);
        AddFeature(panel, "Abas para seus jogos", 285);
        AddFeature(panel, "Favoritos entre PCs", 321);
        AddFeature(panel, "Cofre criptografado", 357);
        AddLabel(panel, "WINDOWS 10  ·  WINDOWS 11", 7, FontStyle.Bold, Color.FromArgb(158, 188, 218), 29, 510, 198, 18);
        AddLabel(panel, "NEURA PLAY  •  " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0"), 7, FontStyle.Regular, Color.FromArgb(131, 162, 194), 29, 532, 190, 16);
        return panel;
    }

    private void BuildCompletePage()
    {
        successGlyph = new SuccessGlyph { Location = new Point(277, 122), Size = new Size(76, 76), BackColor = Canvas };
        completePage.Controls.Add(successGlyph);
        AddLabel(completePage, "Instalação concluída!", 24, FontStyle.Bold, TextMain, 270, 218, 330, 40);
        AddLabel(completePage, "O Neura Play já está instalado e pronto para abrir.\nSeus dados existentes foram preservados.", 10, FontStyle.Regular, TextSoft, 272, 266, 370, 52);
        Button finish = MakeButton("Concluir", false);
        finish.Location = new Point(480, 497);
        finish.Size = new Size(120, 40);
        finish.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        finish.Click += delegate { Close(); };
        Button open = MakeButton("Abrir Neura Play", true);
        open.Location = new Point(324, 497);
        open.Size = new Size(148, 40);
        open.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        open.Click += delegate { LaunchBrowser(); };
        completePage.Controls.Add(finish);
        completePage.Controls.Add(open);
    }

    private void AddStatusRow(Panel host, string name, string value, bool ok, int row)
    {
        int y = 10 + row * 30;
        Label dot = AddLabel(host, ok ? "●" : "●", 9, FontStyle.Bold, ok ? Color.FromArgb(104, 224, 172) : Color.FromArgb(255, 191, 91), 14, y + 3, 18, 19);
        AddLabel(host, name, 9, FontStyle.Regular, TextMain, 39, y + 2, 330, 20);
        AddLabel(host, value, 8, FontStyle.Bold, ok ? Color.FromArgb(104, 224, 172) : Color.FromArgb(255, 191, 91), 425, y + 3, 120, 18);
    }

    private void AddFeature(Panel panel, string text, int y)
    {
        AddLabel(panel, "•", 15, FontStyle.Bold, Cyan, 30, y - 3, 18, 22);
        AddLabel(panel, text, 9, FontStyle.Regular, Color.FromArgb(222, 237, 251), 50, y, 170, 20);
    }

    private Label AddLabel(Control parent, string text, float size, FontStyle style, Color color, int x, int y, int width, int height)
    {
        Label label = new Label { Text = text, Font = new Font("Segoe UI", size, style), ForeColor = color, BackColor = Color.Transparent, Location = new Point(x, y), Size = new Size(width, height), AutoEllipsis = true };
        parent.Controls.Add(label);
        return label;
    }

    private void AddLine(Control parent, int x, int y, int width)
    {
        Panel line = new Panel { Location = new Point(x, y), Size = new Size(width, 1), BackColor = Color.FromArgb(36, 62, 91), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        parent.Controls.Add(line);
    }

    private Button MakeButton(string text, bool primary)
    {
        SmoothButton button = new SmoothButton { Text = text, FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Surface2, ForeColor = TextMain, Font = new Font("Segoe UI", 9.0f), Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
        button.SetPalette(primary ? Accent : Surface2, primary ? Color.FromArgb(68, 161, 255) : Color.FromArgb(27, 57, 89), primary ? Color.Transparent : Color.FromArgb(45, 83, 123));
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(45, 83, 123);
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(63, 155, 255) : Color.FromArgb(25, 52, 82);
        return button;
    }

    private void Browse_Click(object sender, EventArgs e)
    {
        using (FolderBrowserDialog dialog = new FolderBrowserDialog())
        {
            dialog.Description = "Escolha onde instalar o Neura Play";
            dialog.SelectedPath = Directory.Exists(Path.GetDirectoryName(installPath)) ? Path.GetDirectoryName(installPath) : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            dialog.ShowNewFolderButton = true;
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                installPath = Path.Combine(dialog.SelectedPath, "NeuraPlay");
                pathBox.Text = installPath;
            }
        }
    }

    private void RefreshRequirementAction()
    {
        bool needsDesktop = !PackageInstaller.HasDesktopRuntime();
        bool needsWebView = !PackageInstaller.HasWebView2Runtime();
        installButton.Text = needsDesktop || needsWebView ? "Ver requisitos" : "Instalar Neura Play";
        runtimeValue.Text = needsDesktop ? "Precisa instalar" : "Encontrado";
        runtimeValue.ForeColor = needsDesktop ? Color.FromArgb(255, 191, 91) : Color.FromArgb(104, 224, 172);
        webViewValue.Text = needsWebView ? "Precisa instalar" : "Encontrado";
        webViewValue.ForeColor = needsWebView ? Color.FromArgb(255, 191, 91) : Color.FromArgb(104, 224, 172);
    }

    private void Install_Click(object sender, EventArgs e)
    {
        if (!Environment.Is64BitOperatingSystem)
        {
            ThemeDialog.Show(this, "Este pacote requer Windows de 64 bits.", "Requisito não atendido", false);
            return;
        }
        if (!PackageInstaller.HasDesktopRuntime())
        {
            bool open = ThemeDialog.Show(this, "É necessário instalar o .NET 8 Desktop Runtime x64 antes de continuar. Quer abrir a página oficial de download?", "Falta um requisito", true);
            if (open) Process.Start("https://dotnet.microsoft.com/en-us/download/dotnet/8.0");
            return;
        }
        if (!PackageInstaller.HasWebView2Runtime())
        {
            bool open = ThemeDialog.Show(this, "O motor Microsoft Edge WebView2 não foi encontrado. Quer abrir a página oficial para instalá-lo?", "Falta um requisito", true);
            if (open) Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/");
            return;
        }
        string selectedPath = Path.GetFullPath(pathBox.Text.Trim());
        if (selectedPath.Length < 8 || selectedPath == Path.GetPathRoot(selectedPath))
        {
            ThemeDialog.Show(this, "Escolha uma pasta válida para a instalação.", "Pasta inválida", false);
            return;
        }
        if (Process.GetProcessesByName("NeuraPlay").Length > 0)
        {
            ThemeDialog.Show(this, "Feche o Neura Play antes de instalar ou atualizar.", "O navegador está aberto", false);
            return;
        }
        if (Directory.Exists(selectedPath) && Directory.GetFiles(selectedPath).Length > 0 &&
            !ThemeDialog.Show(this, "Esta pasta já contém arquivos. Continuar atualizará o Neura Play e manterá os dados do navegador?", "Atualizar instalação", true))
            return;

        installPath = selectedPath;
        pathBox.Enabled = false;
        desktopShortcut.Enabled = false;
        openAfterInstall.Enabled = false;
        installButton.Enabled = false;
        statusLabel.Text = "Preparando a instalação…";
        progress.Value = 0;
        worker.RunWorkerAsync();
    }

    private void Worker_DoWork(object sender, DoWorkEventArgs e)
    {
        PackageInstaller.ExtractPayload(installPath, delegate(int value) { worker.ReportProgress(value); });
        string setupCopy = Path.Combine(installPath, "NeuraPlay-Setup.exe");
        string runningSetup = Application.ExecutablePath;
        if (!string.Equals(Path.GetFullPath(runningSetup), Path.GetFullPath(setupCopy), StringComparison.OrdinalIgnoreCase))
            File.Copy(runningSetup, setupCopy, true);
        worker.ReportProgress(96);
    }

    private void Worker_Completed(object sender, RunWorkerCompletedEventArgs e)
    {
        if (e.Error != null)
        {
            pathBox.Enabled = true;
            desktopShortcut.Enabled = true;
            openAfterInstall.Enabled = true;
            installButton.Enabled = true;
            statusLabel.Text = "Não foi possível terminar a instalação.";
            ThemeDialog.Show(this, "A instalação não foi concluída.\n\n" + e.Error.Message, "Erro ao instalar", false);
            return;
        }
        try
        {
            string exe = Path.Combine(installPath, "NeuraPlay.exe");
            Directory.CreateDirectory(PackageInstaller.StartMenuDirectory);
            PackageInstaller.CreateShortcut(Path.Combine(PackageInstaller.StartMenuDirectory, "Neura Play.lnk"), exe, installPath);
            if (desktopShortcut.Checked)
                PackageInstaller.CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Neura Play.lnk"), exe, installPath);
            PackageInstaller.RegisterUninstall(installPath, Path.Combine(installPath, "NeuraPlay-Setup.exe"));
            progress.Value = 100;
            statusLabel.Text = "Concluído. Seus dados do navegador foram preservados.";
            welcomePage.Visible = false;
            completePage.Visible = true;
            successGlyph.Play();
            if (openAfterInstall.Checked)
            {
                System.Windows.Forms.Timer launchTimer = new System.Windows.Forms.Timer { Interval = 1200 };
                launchTimer.Tick += delegate { launchTimer.Stop(); launchTimer.Dispose(); if (!IsDisposed) LaunchBrowser(); };
                launchTimer.Start();
            }
        }
        catch (Exception error)
        {
            ThemeDialog.Show(this, "Os arquivos foram copiados, mas não foi possível criar todos os atalhos.\n\n" + error.Message, "Instalação parcial", false);
        }
    }

    private void LaunchBrowser()
    {
        try { Process.Start(Path.Combine(installPath, "NeuraPlay.exe")); }
        catch (Exception ex) { ThemeDialog.Show(this, ex.Message, "Não foi possível abrir", false); }
        Close();
    }

    private void DragWindow(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, 0x2, 0);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
}

internal sealed class UninstallForm : Form
{
    public UninstallForm()
    {
        Text = "Remover Neura Play";
        ClientSize = new Size(550, 300);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(7, 16, 29);
        ForeColor = Color.FromArgb(238, 245, 253);
        Font = new Font("Segoe UI", 9.0f);
        MaximizeBox = false;
        Icon = InstallerBrand.CreateIcon();
        Label title = new Label { Text = "Remover Neura Play", Font = new Font("Segoe UI", 19.0f, FontStyle.Bold), ForeColor = Color.FromArgb(238, 245, 253), Location = new Point(28, 30), Size = new Size(470, 38) };
        Label message = new Label { Text = "O programa e os atalhos serão removidos deste PC.\n\nSeu perfil, histórico, favoritos, senhas locais e cofre do Drive serão preservados.", Font = new Font("Segoe UI", 10.0f), ForeColor = Color.FromArgb(163, 188, 211), Location = new Point(30, 88), Size = new Size(480, 80) };
        Button cancel = new Button { Text = "Cancelar", Location = new Point(286, 214), Size = new Size(100, 38), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(17, 38, 63), ForeColor = Color.White };
        cancel.FlatAppearance.BorderColor = Color.FromArgb(45, 83, 123);
        cancel.Click += delegate { Close(); };
        Button remove = new Button { Text = "Remover", Location = new Point(394, 214), Size = new Size(110, 38), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(194, 62, 78), ForeColor = Color.White, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };
        remove.FlatAppearance.BorderSize = 0;
        remove.Click += Remove_Click;
        Controls.Add(title);
        Controls.Add(message);
        Controls.Add(cancel);
        Controls.Add(remove);
    }

    private void Remove_Click(object sender, EventArgs e)
    {
        if (Process.GetProcessesByName("NeuraPlay").Length > 0)
        {
            ThemeDialog.Show(this, "Feche o Neura Play e execute a desinstalação novamente.", "O navegador está aberto", false);
            return;
        }
        string install = PackageInstaller.RegisteredInstallDirectory;
        try
        {
            string startMenu = PackageInstaller.StartMenuDirectory;
            if (Directory.Exists(startMenu)) Directory.Delete(startMenu, true);
            string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Neura Play.lnk");
            if (File.Exists(desktop)) File.Delete(desktop);
            PackageInstaller.RemoveUninstall();
            string cleanup = Path.Combine(Path.GetTempPath(), "NeuraPlay-remove-" + Guid.NewGuid().ToString("N") + ".cmd");
            string contents = "@echo off\r\nping 127.0.0.1 -n 3 > nul\r\nrmdir /s /q \"" + install + "\"\r\ndel \"%~f0\"\r\n";
            File.WriteAllText(cleanup, contents, Encoding.ASCII);
            ProcessStartInfo info = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec"), "/c \"\"" + cleanup + "\"\"");
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            info.UseShellExecute = false;
            Process.Start(info);
            Close();
        }
        catch (Exception ex) { ThemeDialog.Show(this, "Não foi possível concluir a remoção.\n\n" + ex.Message, "Erro ao desinstalar", false); }
    }
}

internal static class ThemeDialog
{
    public static bool Show(IWin32Window owner, string message, string title, bool question)
    {
        using (Form dialog = new Form())
        {
            dialog.Text = title;
            dialog.ClientSize = new Size(465, question ? 230 : 210);
            dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
            dialog.StartPosition = FormStartPosition.CenterParent;
            dialog.MaximizeBox = false;
            dialog.MinimizeBox = false;
            dialog.BackColor = Color.FromArgb(7, 16, 29);
            dialog.ForeColor = Color.FromArgb(238, 245, 253);
            dialog.Font = new Font("Segoe UI", 9.0f);
            Label heading = new Label { Text = title, Font = new Font("Segoe UI", 15.0f, FontStyle.Bold), Location = new Point(24, 20), Size = new Size(415, 32), ForeColor = Color.FromArgb(238, 245, 253) };
            Label body = new Label { Text = message, Font = new Font("Segoe UI", 9.0f), Location = new Point(25, 65), Size = new Size(410, question ? 85 : 80), ForeColor = Color.FromArgb(163, 188, 211) };
            Button primary = new Button { Text = question ? "Continuar" : "Fechar", Location = new Point(question ? 300 : 335, question ? 170 : 150), Size = new Size(105, 36), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(38, 137, 255), ForeColor = Color.White, DialogResult = DialogResult.Yes };
            primary.FlatAppearance.BorderSize = 0;
            dialog.Controls.Add(heading);
            dialog.Controls.Add(body);
            dialog.Controls.Add(primary);
            if (question)
            {
                Button secondary = new Button { Text = "Voltar", Location = new Point(190, 170), Size = new Size(100, 36), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(17, 38, 63), ForeColor = Color.White, DialogResult = DialogResult.No };
                secondary.FlatAppearance.BorderColor = Color.FromArgb(45, 83, 123);
                dialog.Controls.Add(secondary);
                dialog.CancelButton = secondary;
            }
            else dialog.CancelButton = primary;
            dialog.AcceptButton = primary;
            return dialog.ShowDialog(owner) == DialogResult.Yes;
        }
    }
}

internal sealed class BrandPanel : Panel
{
    public BrandPanel() { DoubleBuffered = true; }
    protected override void OnPaint(PaintEventArgs e)
    {
        using (LinearGradientBrush brush = new LinearGradientBrush(ClientRectangle, Color.FromArgb(8, 30, 58), Color.FromArgb(12, 48, 82), 100f))
            e.Graphics.FillRectangle(brush, ClientRectangle);
        using (Pen pen = new Pen(Color.FromArgb(38, 86, 134))) e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
        using (SolidBrush glow = new SolidBrush(Color.FromArgb(24, 37, 143, 255)))
            e.Graphics.FillEllipse(glow, -100, 385, 350, 300);
        base.OnPaint(e);
    }
}

internal sealed class RoundedCard : Panel
{
    public RoundedCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color parent = Parent == null ? Color.FromArgb(7, 16, 29) : Parent.BackColor;
        e.Graphics.Clear(parent);
        Rectangle shadowRect = new Rectangle(1, 2, Math.Max(1, Width - 3), Math.Max(1, Height - 4));
        using (GraphicsPath shadowPath = GraphicsUtil.RoundedRectangle(shadowRect, 9))
        using (SolidBrush shadow = new SolidBrush(Color.FromArgb(45, 0, 0, 0)))
            e.Graphics.FillPath(shadow, shadowPath);
        Rectangle cardRect = new Rectangle(0, 0, Math.Max(1, Width - 2), Math.Max(1, Height - 3));
        using (GraphicsPath cardPath = GraphicsUtil.RoundedRectangle(cardRect, 9))
        using (SolidBrush fill = new SolidBrush(BackColor))
        using (Pen border = new Pen(Color.FromArgb(42, 77, 114)))
        {
            e.Graphics.FillPath(fill, cardPath);
            e.Graphics.DrawPath(border, cardPath);
        }
    }
}

internal sealed class SmoothButton : Button
{
    private readonly System.Windows.Forms.Timer timer;
    private Color normalColor;
    private Color hoverColor;
    private Color downColor;
    private Color startColor;
    private Color targetColor;
    private Color borderColor;
    private int frame;

    public SmoothButton()
    {
        DoubleBuffered = true;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        timer = new System.Windows.Forms.Timer { Interval = 15 };
        timer.Tick += delegate
        {
            frame++;
            float t = Math.Min(1f, frame / 8f);
            t = t * t * (3f - 2f * t);
            BackColor = GraphicsUtil.Lerp(startColor, targetColor, t);
            Invalidate();
            if (frame >= 8) timer.Stop();
        };
    }

    public void SetPalette(Color normal, Color hover, Color border)
    {
        normalColor = normal;
        hoverColor = hover;
        downColor = Color.FromArgb(Math.Max(0, normal.R - 18), Math.Max(0, normal.G - 18), Math.Max(0, normal.B - 18));
        borderColor = border;
        BackColor = normal;
    }

    private void Animate(Color target)
    {
        timer.Stop();
        frame = 0;
        startColor = BackColor;
        targetColor = target;
        timer.Start();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Animate(hoverColor); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Animate(normalColor); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Animate(downColor); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Animate(ClientRectangle.Contains(e.Location) ? hoverColor : normalColor); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle rect = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using (GraphicsPath path = GraphicsUtil.RoundedRectangle(rect, 8))
        using (SolidBrush fill = new SolidBrush(Enabled ? BackColor : Color.FromArgb(31, 44, 59)))
        using (Pen border = new Pen(borderColor, 1f))
        {
            e.Graphics.FillPath(fill, path);
            if (borderColor.A > 0) e.Graphics.DrawPath(border, path);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, rect, Enabled ? ForeColor : Color.FromArgb(120, 140, 160), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class SmoothProgressBar : Control
{
    private readonly System.Windows.Forms.Timer timer;
    private int currentValue;
    private int targetValue;

    public SmoothProgressBar()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        timer = new System.Windows.Forms.Timer { Interval = 15 };
        timer.Tick += delegate
        {
            int difference = targetValue - currentValue;
            if (difference == 0) { timer.Stop(); return; }
            currentValue += Math.Sign(difference) * Math.Max(1, Math.Abs(difference) / 4);
            Invalidate();
        };
    }

    public int Value
    {
        get { return targetValue; }
        set { targetValue = Math.Max(0, Math.Min(100, value)); if (!timer.Enabled) timer.Start(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle track = new Rectangle(0, 1, Math.Max(1, Width - 1), Math.Max(2, Height - 2));
        using (GraphicsPath trackPath = GraphicsUtil.RoundedRectangle(track, Height / 2))
        using (SolidBrush trackBrush = new SolidBrush(Color.FromArgb(25, 48, 75)))
        using (Pen border = new Pen(Color.FromArgb(42, 77, 114)))
        {
            e.Graphics.FillPath(trackBrush, trackPath);
            e.Graphics.DrawPath(border, trackPath);
        }
        int fillWidth = (int)Math.Round((Width - 3) * (currentValue / 100.0));
        if (fillWidth > 1)
        {
            Rectangle fill = new Rectangle(1, 2, fillWidth, Math.Max(1, Height - 4));
            using (GraphicsPath fillPath = GraphicsUtil.RoundedRectangle(fill, Height / 2))
            using (LinearGradientBrush gradient = new LinearGradientBrush(fill, Color.FromArgb(39, 130, 255), Color.FromArgb(81, 216, 255), 0f))
            using (Pen glow = new Pen(Color.FromArgb(90, 172, 236, 255), 1f))
            {
                e.Graphics.FillPath(gradient, fillPath);
                if (fill.Width > 12) e.Graphics.DrawLine(glow, fill.Left + 5, fill.Top + 1, fill.Right - 5, fill.Top + 1);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class SuccessGlyph : Control
{
    private readonly System.Windows.Forms.Timer timer;
    private int step;

    public SuccessGlyph()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        timer = new System.Windows.Forms.Timer { Interval = 18 };
        timer.Tick += delegate { step = Math.Min(12, step + 1); Invalidate(); if (step >= 12) timer.Stop(); };
    }

    public void Play() { step = 0; timer.Stop(); timer.Start(); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle circle = new Rectangle(4, 4, Width - 9, Height - 9);
        using (SolidBrush glow = new SolidBrush(Color.FromArgb(25, 77, 220, 174)))
        using (Pen outline = new Pen(Color.FromArgb(113, 230, 189), 2.5f))
        {
            e.Graphics.FillEllipse(glow, circle);
            e.Graphics.DrawEllipse(outline, circle);
        }
        if (step > 0)
        {
            PointF a = new PointF(Width * 0.28f, Height * 0.52f);
            PointF b = new PointF(Width * 0.44f, Height * 0.66f);
            PointF c = new PointF(Width * 0.73f, Height * 0.36f);
            using (Pen check = new Pen(Color.FromArgb(113, 230, 189), 4.2f))
            {
                check.StartCap = LineCap.Round;
                check.EndCap = LineCap.Round;
                check.LineJoin = LineJoin.Round;
                if (step <= 5)
                {
                    float t = step / 5f;
                    e.Graphics.DrawLine(check, a, new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
                }
                else
                {
                    e.Graphics.DrawLine(check, a, b);
                    float t = (step - 5) / 7f;
                    e.Graphics.DrawLine(check, b, new PointF(b.X + (c.X - b.X) * t, b.Y + (c.Y - b.Y) * t));
                }
            }
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
}

internal static class GraphicsUtil
{
    public static GraphicsPath RoundedRectangle(Rectangle rectangle, int radius)
    {
        GraphicsPath path = new GraphicsPath();
        int diameter = Math.Max(2, Math.Min(radius * 2, Math.Min(rectangle.Width, rectangle.Height)));
        Rectangle arc = new Rectangle(rectangle.X, rectangle.Y, diameter, diameter);
        path.AddArc(arc, 180, 90);
        arc.X = rectangle.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = rectangle.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = rectangle.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color Lerp(Color a, Color b, float t)
    {
        return Color.FromArgb(
            (int)(a.A + (b.A - a.A) * t),
            (int)(a.R + (b.R - a.R) * t),
            (int)(a.G + (b.G - a.G) * t),
            (int)(a.B + (b.B - a.B) * t));
    }
}
