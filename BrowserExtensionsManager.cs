using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace ultra_browser;

public partial class MainWindow
{
    private const string MetaMaskChromeExtensionId = "nkbihfbeogaeaoehlefnkodbefgpgknn";
    private const string UrbanVpnChromeExtensionId = "eppiocemhmnlbhjplcgkofciiegomcon";

    private async Task OpenUrbanVpnFromStartPageAsync(BrowserTab tab)
    {
        if (tab.IsClosed || tab.IsPrivate || tab.WebView?.CoreWebView2 is not { } core)
            return;

        try
        {
            var extensions = await core.Profile.GetBrowserExtensionsAsync();
            var urbanVpn = extensions.FirstOrDefault(extension =>
                string.Equals(extension.Id, UrbanVpnChromeExtensionId, StringComparison.OrdinalIgnoreCase));
            if (urbanVpn is null)
            {
                StatusText.Text = "Urban VPN não está instalada neste perfil. Instale-a pelo menu Extensões e tente novamente.";
                return;
            }
            if (!urbanVpn.IsEnabled)
            {
                StatusText.Text = "Urban VPN está desativada neste perfil. Ative-a no menu Extensões para abrir.";
                return;
            }

            var extensionPage = FindExtensionInterfacePage(tab, urbanVpn.Id);
            if (extensionPage is null)
            {
                StatusText.Text = "Não encontrei a interface da Urban VPN. Atualize ou reinstale a extensão neste perfil.";
                return;
            }

            await OpenExtensionPopupWindowAsync(tab, urbanVpn.Id, urbanVpn.Name, extensionPage.Value.Url);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText.Text = "Não foi possível abrir a extensão Urban VPN neste perfil.";
            Debug.WriteLine($"Urban VPN extension open failed: {ex}");
        }
    }

    private async void Extensions_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
        {
            StatusText.Text = "Selecione uma aba para abrir as extensões";
            return;
        }

        await OpenExtensionsManagerAsync(tab);
    }

    private async Task OpenExtensionsManagerAsync(BrowserTab tab)
    {

        if (tab.IsPrivate)
        {
            MessageBox.Show(this,
                "O gerenciador de extensões fica disponível nas abas normais do perfil. As extensões não são carregadas em abas anônimas.",
                "Extensões do perfil", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            await EnsureTabLoadedAsync(tab);
            if (tab.WebView?.CoreWebView2 is not { } core)
            {
                StatusText.Text = "Não foi possível preparar o perfil para carregar extensões";
                return;
            }

            ShowExtensionsManager(tab, core.Profile);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText.Text = "Não foi possível abrir o gerenciador de extensões";
            MessageBox.Show(this, ex.Message, "Gerenciador de extensões", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowExtensionsManager(BrowserTab tab, CoreWebView2Profile browserProfile)
    {
        var window = new Window
        {
            Title = $"Extensões · {tab.Profile.Name}",
            Icon = Icon,
            Owner = this,
            Width = 790,
            Height = 610,
            MinWidth = 620,
            MinHeight = 450,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };

        var root = new Grid { Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ApplyNeuraWindowChrome(window, root, "Gerenciador de extensões");

        var body = new Grid { Margin = new Thickness(20, 17, 20, 16) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        heading.Children.Add(new TextBlock
        {
            Text = "Extensões do perfil " + tab.Profile.Name,
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(236, 245, 253))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "As extensões ficam separadas por perfil. Você pode carregar uma pasta local ou instalar pelo link da Chrome Web Store.",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(150, 174, 197)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        });
        Grid.SetRow(heading, 0);
        body.Children.Add(heading);

        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var installButton = MakeVaultButton("＋  Instalar pasta", primary: true);
        var storeButton = MakeVaultButton("Chrome Web Store");
        var refreshButton = MakeVaultButton("Atualizar lista");
        toolbar.Children.Add(installButton);
        toolbar.Children.Add(storeButton);
        toolbar.Children.Add(refreshButton);
        Grid.SetRow(toolbar, 1);
        body.Children.Add(toolbar);

        var extensionCards = new StackPanel { Margin = new Thickness(0, 0, 2, 0) };
        var extensionScroll = new ScrollViewer
        {
            Content = extensionCards,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        if (TryFindResource("NeuraDarkScrollBar") is Style scrollBarStyle)
            extensionScroll.Resources[typeof(ScrollBar)] = scrollBarStyle;
        Grid.SetRow(extensionScroll, 2);
        body.Children.Add(extensionScroll);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var note = new TextBlock
        {
            Text = "Extensões podem acessar sites conforme as permissões pedidas. O Neura abre a página de interface declarada em uma janela pop-up própria; algumas extensões podem depender de recursos que só existem na barra nativa do navegador.",
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(128, 151, 173)),
            TextWrapping = TextWrapping.Wrap
        };
        var status = new TextBlock
        {
            Text = "Carregando extensões…",
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 199, 255)),
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        footer.Children.Add(note);
        footer.Children.Add(status);
        Grid.SetRow(footer, 3);
        body.Children.Add(footer);

        async Task RefreshExtensionsAsync()
        {
            refreshButton.IsEnabled = false;
            status.Text = "Carregando extensões do perfil…";
            extensionCards.Children.Clear();
            try
            {
                var extensions = await browserProfile.GetBrowserExtensionsAsync();
                if (extensions.Count == 0)
                {
                    var emptyCard = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(9, 22, 36)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(29, 56, 85)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(16),
                        Margin = new Thickness(0, 0, 0, 8),
                        Child = new StackPanel()
                    };
                    ((StackPanel)emptyCard.Child).Children.Add(new TextBlock
                    {
                        Text = "Nenhuma extensão instalada neste perfil",
                        Foreground = new SolidColorBrush(Color.FromRgb(220, 236, 250)),
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold
                    });
                    ((StackPanel)emptyCard.Child).Children.Add(new TextBlock
                    {
                        Text = "Use “Instalar extensão” e escolha o manifest.json de uma extensão Chromium compatível já extraída.",
                        Foreground = new SolidColorBrush(Color.FromRgb(144, 167, 190)),
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 5, 0, 0)
                    });
                    extensionCards.Children.Add(emptyCard);
                }

                foreach (var extension in extensions.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
                    AddExtensionCard(extension);

                status.Text = $"{extensions.Count} extensão(ões) neste perfil";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                status.Text = "Não foi possível ler as extensões: " + ex.Message;
            }
            finally
            {
                refreshButton.IsEnabled = true;
            }
        }

        void AddExtensionCard(CoreWebView2BrowserExtension extension)
        {
            var isNeuraManaged = IsNeuraManagedExtension(extension);
            var extensionId = extension.Id;
            var extensionName = extension.Name;
            var extensionPage = FindExtensionInterfacePage(tab, extensionId);
            var extensionPageUrl = extensionPage?.Url;
            var usesSidePanel = extensionPage?.UsesSidePanel == true;
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(9, 22, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(29, 56, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 10, 11, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            details.Children.Add(new TextBlock
            {
                Text = extensionName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(225, 239, 251)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            details.Children.Add(new TextBlock
            {
                Text = isNeuraManaged ? "Integrada ao Neura Play · controle pelo botão Bloqueador" : "ID: " + extensionId,
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromRgb(128, 151, 173)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 8, 0)
            });
            Grid.SetColumn(details, 0);
            layout.Children.Add(details);

            var openPopup = MakeVaultButton("Abrir pop-up");
            openPopup.Margin = new Thickness(7, 0, 0, 0);
            openPopup.IsEnabled = extensionPageUrl is not null && extension.IsEnabled;
            openPopup.ToolTip = extensionPageUrl is null
                ? "Esta extensão não declara uma interface de pop-up ou painel lateral."
                : usesSidePanel
                    ? "Abrir a página do painel lateral em um pop-up do Neura. Alguns recursos podem depender da barra lateral nativa do navegador."
                : !extension.IsEnabled
                    ? "Ative a extensão antes de abri-la."
                    : "Abrir a interface da extensão em uma janela pop-up do Neura Play.";
            openPopup.Click += (_, _) =>
            {
                if (extensionPageUrl is null || !extension.IsEnabled)
                    return;
                window.Closed += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background,
                    new Action(() => _ = OpenExtensionPopupWindowAsync(tab, extensionId, extensionName, extensionPageUrl)));
                window.Close();
            };
            Grid.SetColumn(openPopup, 1);
            layout.Children.Add(openPopup);

            var toggle = MakeVaultButton(extension.IsEnabled ? "Desativar" : "Ativar");
            toggle.Margin = new Thickness(7, 0, 0, 0);
            toggle.IsEnabled = !isNeuraManaged;
            toggle.ToolTip = isNeuraManaged ? "Esta extensão é controlada pelo botão Bloqueador do Neura Play." : "Ativar ou desativar esta extensão no perfil atual.";
            toggle.Click += async (_, _) =>
            {
                toggle.IsEnabled = false;
                try
                {
                    await extension.EnableAsync(!extension.IsEnabled);
                    status.Text = extension.IsEnabled ? $"{extension.Name} ativada" : $"{extension.Name} desativada";
                    await RefreshExtensionsAsync();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    toggle.IsEnabled = true;
                    status.Text = $"Não foi possível alterar {extension.Name}: {ex.Message}";
                }
            };
            Grid.SetColumn(toggle, 2);
            layout.Children.Add(toggle);

            var remove = MakeVaultButton("Remover");
            remove.Margin = new Thickness(7, 0, 0, 0);
            remove.IsEnabled = !isNeuraManaged;
            remove.ToolTip = isNeuraManaged ? "O bloqueador integrado é gerenciado pelo Neura Play." : "Remover esta extensão do perfil atual.";
            remove.Click += async (_, _) =>
            {
                var answer = MessageBox.Show(window,
                    $"Remover “{extension.Name}” do perfil “{tab.Profile.Name}”? Essa ação também desativa a extensão nas abas deste perfil.",
                    "Remover extensão", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes)
                    return;

                remove.IsEnabled = false;
                try
                {
                    await extension.RemoveAsync();
                    ChromeWebStoreExtensionInstaller.RemoveManagedCopy(GetProfileDataDirectory(tab.Profile.Id), extension.Id);
                    status.Text = $"{extension.Name} removida do perfil";
                    await RefreshExtensionsAsync();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    remove.IsEnabled = true;
                    status.Text = $"Não foi possível remover {extension.Name}: {ex.Message}";
                }
            };
            Grid.SetColumn(remove, 3);
            layout.Children.Add(remove);

            card.Child = layout;
            extensionCards.Children.Add(card);
        }

        async Task InstallExtensionAsync()
        {
            var dialog = new OpenFileDialog
            {
                Title = "Escolha o manifest.json da extensão extraída",
                Filter = "Manifest da extensão (manifest.json)|manifest.json",
                FileName = "manifest.json",
                CheckFileExists = true,
                CheckPathExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(window) != true)
                return;

            installButton.IsEnabled = false;
            try
            {
                var manifestPath = Path.GetFullPath(dialog.FileName);
                var extensionDirectory = Path.GetDirectoryName(manifestPath)
                    ?? throw new InvalidDataException("A pasta do manifest.json não é válida.");
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
                var manifest = document.RootElement;
                if (!manifest.TryGetProperty("manifest_version", out var manifestVersionElement) ||
                    !manifestVersionElement.TryGetInt32(out var manifestVersion) ||
                    manifestVersion is not (2 or 3))
                    throw new InvalidDataException("O manifest precisa declarar manifest_version 2 ou 3.");
                var extensionName = manifest.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(extensionName))
                    extensionName = Path.GetFileName(extensionDirectory);
                var requestedPermissions = ReadManifestPermissions(manifest);
                var permissionSummary = requestedPermissions.Count == 0
                    ? "O manifest não lista permissões explícitas."
                    : "Permissões declaradas: " + string.Join(", ", requestedPermissions.Take(8)) + (requestedPermissions.Count > 8 ? $" e mais {requestedPermissions.Count - 8}" : "") + ".";
                var confirmation = MessageBox.Show(window,
                    $"Instalar “{extensionName}” no perfil “{tab.Profile.Name}”?\n\n{permissionSummary}\n\nExtensões podem executar código e acessar sites de acordo com essas permissões. Instale somente extensões de fontes em que confia.",
                    "Confirmar instalação", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (confirmation != MessageBoxResult.Yes)
                    return;

                status.Text = $"Instalando {extensionName}…";
                var installed = await browserProfile.AddBrowserExtensionAsync(extensionDirectory);
                await installed.EnableAsync(true);
                StatusText.Text = $"Extensão instalada no perfil {tab.Profile.Name}";
                await RefreshExtensionsAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                status.Text = "Falha ao instalar: " + ex.Message;
                MessageBox.Show(window, ex.Message, "Não foi possível instalar a extensão", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                installButton.IsEnabled = true;
            }
        }

        async Task InstallFromChromeStoreAsync()
        {
            var initialLink = tab.WebView?.CoreWebView2.Source ?? tab.Url;
            var storeLink = ShowChromeStoreLinkDialog(window, initialLink);
            if (storeLink is null)
                return;
            if (!ChromeWebStoreExtensionInstaller.TryGetExtensionId(storeLink, out var requestedId))
            {
                status.Text = "Link ou ID da Chrome Web Store inválido";
                return;
            }

            var currentExtensions = await browserProfile.GetBrowserExtensionsAsync();
            if (currentExtensions.Any(item => string.Equals(item.Id, requestedId, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(window,
                    "Essa extensão já está neste perfil. Remova a versão atual antes de instalar outra versão da loja.",
                    "Extensão já instalada", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            PreparedChromeStoreExtension? prepared = null;
            string? profileDirectory = null;
            storeButton.IsEnabled = false;
            installButton.IsEnabled = false;
            refreshButton.IsEnabled = false;
            try
            {
                status.Text = "Baixando e validando o pacote da Chrome Web Store…";
                var browserVersion = tab.WebView?.CoreWebView2.Environment.BrowserVersionString ?? "132.0.0.0";
                prepared = await ChromeWebStoreExtensionInstaller.DownloadAndPrepareAsync(storeLink, browserVersion);
                var permissionSummary = prepared.Permissions.Count == 0
                    ? "O manifest não declara permissões explícitas."
                    : "Permissões: " + string.Join(", ", prepared.Permissions.Take(10)) + (prepared.Permissions.Count > 10 ? $" e mais {prepared.Permissions.Count - 10}" : "") + ".";
                var compatibilitySummary = prepared.CompatibilityWarnings.Count == 0
                    ? "Não encontrei dependências de interface conhecidas no manifest. Isso não garante compatibilidade total; algumas falhas só aparecem ao usar a extensão."
                    : "Avisos de compatibilidade:\n• " + string.Join("\n• ", prepared.CompatibilityWarnings) + "\n\nA análise usa o manifest; não consegue prever todas as APIs usadas pelo código da extensão. Algumas falhas só aparecem ao usar.";
                var confirmation = MessageBox.Show(window,
                    $"Extensão: {prepared.Name}\nVersão: {prepared.Version}\nID: {prepared.Id}\n\n{permissionSummary}\n\n{compatibilitySummary}\n\nInstalar no perfil “{tab.Profile.Name}”?",
                    "Revisar extensão antes de instalar", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (confirmation != MessageBoxResult.Yes)
                    return;

                status.Text = $"Instalando {prepared.Name} no perfil…";
                profileDirectory = ChromeWebStoreExtensionInstaller.MoveToProfile(prepared, GetProfileDataDirectory(tab.Profile.Id));
                var installed = await browserProfile.AddBrowserExtensionAsync(profileDirectory);
                await installed.EnableAsync(true);
                StatusText.Text = $"{prepared.Name} instalada no perfil {tab.Profile.Name}";
                status.Text = "Instalada. Teste no site apropriado; o manifest não detecta todas as incompatibilidades.";
                await RefreshExtensionsAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (profileDirectory is not null)
                    ChromeWebStoreExtensionInstaller.RemoveManagedCopy(GetProfileDataDirectory(tab.Profile.Id), requestedId);
                status.Text = "Falha ao instalar da Chrome Web Store: " + ex.Message;
                MessageBox.Show(window, ex.Message, "Não foi possível instalar", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (prepared is not null)
                    ChromeWebStoreExtensionInstaller.CleanupTemporary(prepared);
                storeButton.IsEnabled = true;
                installButton.IsEnabled = true;
                refreshButton.IsEnabled = true;
            }
        }

        installButton.Click += async (_, _) => await InstallExtensionAsync();
        storeButton.Click += async (_, _) => await InstallFromChromeStoreAsync();
        refreshButton.Click += async (_, _) => await RefreshExtensionsAsync();
        window.Loaded += async (_, _) => await RefreshExtensionsAsync();
        window.Content = root;
        StatusText.Text = $"Extensões do perfil {tab.Profile.Name}";
        window.ShowDialog();
    }

    private string? ShowChromeStoreLinkDialog(Window owner, string? currentAddress)
    {
        var dialog = new Window
        {
            Title = "Instalar da Chrome Web Store",
            Icon = Icon,
            Owner = owner,
            Width = 590,
            Height = 245,
            MinWidth = 530,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var body = new Grid { Margin = new Thickness(18) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(new TextBlock
        {
            Text = "Cole o link da página da extensão na Chrome Web Store. Se você abriu a página da extensão nesta aba, o link já será preenchido.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(170, 192, 212)),
            FontSize = 11
        });
        var linkBox = new TextBox
        {
            Text = ChromeWebStoreExtensionInstaller.TryGetExtensionId(currentAddress, out _) ? currentAddress : "",
            Margin = new Thickness(0, 12, 0, 8),
            Padding = new Thickness(9, 7, 9, 7),
            FontSize = 12,
            Background = new SolidColorBrush(Color.FromRgb(7, 17, 28)),
            Foreground = new SolidColorBrush(Color.FromRgb(230, 240, 250)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(40, 86, 126)),
            CaretBrush = Brushes.White
        };
        Grid.SetRow(linkBox, 1);
        body.Children.Add(linkBox);
        var note = new TextBlock
        {
            Text = "O Neura baixa o CRX3 da loja, confere a assinatura e o ID e mostra os avisos encontrados no manifest antes de instalar.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(125, 150, 174)),
            FontSize = 10
        };
        Grid.SetRow(note, 2);
        body.Children.Add(note);

        string? acceptedLink = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = MakeVaultButton("Cancelar");
        var accept = MakeVaultButton("Continuar", primary: true);
        cancel.Click += (_, _) => dialog.DialogResult = false;
        accept.Click += (_, _) =>
        {
            if (!ChromeWebStoreExtensionInstaller.TryGetExtensionId(linkBox.Text, out _))
            {
                MessageBox.Show(dialog, "Cole um link seguro https://chromewebstore.google.com/... ou um ID válido de 32 letras.", "Link inválido", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            acceptedLink = (linkBox.Text ?? string.Empty).Trim();
            dialog.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        Grid.SetRow(buttons, 3);
        body.Children.Add(buttons);
        dialog.Content = WrapNeuraDialog(dialog, "Chrome Web Store", body);
        dialog.Loaded += (_, _) => { linkBox.Focus(); linkBox.SelectAll(); };
        return dialog.ShowDialog() == true ? acceptedLink : null;
    }

    private bool IsNeuraManagedExtension(CoreWebView2BrowserExtension extension)
    {
        if (!string.Equals(extension.Name, AdBlockRules.ExtensionDisplayName, StringComparison.OrdinalIgnoreCase))
            return false;

        return Application.Current.Windows.OfType<MainWindow>()
            .SelectMany(window => window._adBlockStates.Values)
            .Any(state => string.Equals(state.Extension?.Id, extension.Id, StringComparison.OrdinalIgnoreCase));
    }

    private (string Url, bool UsesSidePanel)? FindExtensionInterfacePage(BrowserTab tab, string extensionId)
    {
        if (extensionId.Length != 32 || extensionId.Any(character => character is < 'a' or > 'p'))
            return null;

        var extensionParent = Path.Combine(GetProfileDataDirectory(tab.Profile.Id), "BrowserExtensions", "ChromeWebStore", extensionId);
        if (!Directory.Exists(extensionParent))
            return null;

        foreach (var extensionDirectory in Directory.EnumerateDirectories(extensionParent)
                     .OrderByDescending(path => Directory.GetLastWriteTimeUtc(path)))
        {
            try
            {
                var marker = Path.Combine(extensionDirectory, ".neura-cws-id");
                if (!File.Exists(marker) || !string.Equals(File.ReadAllText(marker).Trim(), extensionId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var manifestPath = Path.Combine(extensionDirectory, "manifest.json");
                if (!File.Exists(manifestPath))
                    continue;

                using var manifestDocument = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var manifest = manifestDocument.RootElement;
                string? uiPath = null;
                var usesSidePanel = false;
                foreach (var (sectionName, pathName, isSidePanel) in new[]
                         {
                             ("action", "default_popup", false),
                             ("browser_action", "default_popup", false),
                             ("page_action", "default_popup", false),
                             ("side_panel", "default_path", true)
                         })
                {
                    if (manifest.TryGetProperty(sectionName, out var action) &&
                        action.ValueKind == JsonValueKind.Object &&
                        action.TryGetProperty(pathName, out var page) &&
                        page.ValueKind == JsonValueKind.String)
                    {
                        uiPath = page.GetString();
                        if (!string.IsNullOrWhiteSpace(uiPath))
                        {
                            usesSidePanel = isSidePanel;
                            break;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(uiPath))
                    continue;

                // MetaMask already ships a full-page UI that can run without the native side panel.
                if (usesSidePanel && extensionId == MetaMaskChromeExtensionId &&
                    File.Exists(Path.Combine(extensionDirectory, "home.html")))
                {
                    uiPath = "home.html";
                    usesSidePanel = false;
                }

                var relativePath = uiPath.Replace('\\', '/');
                var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (relativePath.StartsWith('/') || segments.Length == 0 || segments.Any(segment => segment is "." or ".." || segment.Contains(':')))
                    continue;

                var root = Path.GetFullPath(extensionDirectory) + Path.DirectorySeparatorChar;
                var filePath = Path.GetFullPath(Path.Combine(extensionDirectory, Path.Combine(segments)));
                if (!filePath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(filePath))
                    continue;

                var encodedPath = string.Join('/', segments.Select(Uri.EscapeDataString));
                return ($"chrome-extension://{extensionId}/{encodedPath}", usesSidePanel);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                Debug.WriteLine($"Não foi possível localizar a interface de {extensionId}: {ex.Message}");
            }
        }

        return null;
    }

    private async Task OpenExtensionPopupWindowAsync(BrowserTab sourceTab, string extensionId, string extensionName, string pageUrl)
    {
        bool IsExtensionPage(Uri target) => target.Scheme == "chrome-extension" &&
            target.Host.Equals(extensionId, StringComparison.OrdinalIgnoreCase);

        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) ||
            !IsExtensionPage(uri))
        {
            StatusText.Text = "A página interna da extensão não passou na validação";
            return;
        }

        if (sourceTab.IsClosed || _closeAfterSave)
            return;

        var popup = new Window
        {
            Title = extensionName,
            Icon = Icon,
            Owner = this,
            Width = 430,
            Height = 680,
            MinWidth = 350,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var root = new Grid { Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ApplyNeuraWindowChrome(popup, root, extensionName);
        var view = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        Grid.SetRow(view, 1);
        root.Children.Add(view);
        var notice = new TextBlock
        {
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = popup.Foreground,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(notice, 1);
        root.Children.Add(notice);
        popup.Content = root;
        var popupClosed = false;
        var viewStopped = false;

        void StopView()
        {
            if (viewStopped)
                return;

            viewStopped = true;
            view.Visibility = Visibility.Collapsed;
            try { view.Dispose(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Debug.WriteLine(ex); }
        }

        void ShowNotice(string message, string detail)
        {
            // Run after WebView2 returns from its callback before disposing the controller.
            popup.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (popupClosed || viewStopped)
                    return;

                App.WriteCrashLog("ExtensionPopup", new InvalidOperationException($"ExtensionId={extensionId}; {detail}"));
                StopView();
                notice.Text = message;
                notice.Visibility = Visibility.Visible;
                StatusText.Text = message;
            }));
        }

        void OpenExternalLink(Uri target)
        {
            popup.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (popupClosed || viewStopped || _closeAfterSave)
                    return;

                try
                {
                    OpenAddressInNewTab(sourceTab, target.AbsoluteUri);
                    StatusText.Text = "Link externo aberto em uma guia do Neura Play";
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    StatusText.Text = "Não foi possível abrir o link em uma guia do Neura Play";
                    Debug.WriteLine(ex);
                }
            }));
        }

        popup.Closed += (_, _) =>
        {
            popupClosed = true;
            StopView();
        };

        try
        {
            popup.Show();
            StatusText.Text = $"Abrindo {extensionName} em uma janela pop-up…";
            var environment = await GetProfileEnvironmentAsync(sourceTab.ProfileRuntime);
            if (popupClosed)
                return;

            await view.EnsureCoreWebView2Async(environment);
            if (popupClosed)
                return;

            var core = view.CoreWebView2;
            core.Settings.IsBuiltInErrorPageEnabled = true;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.LaunchingExternalUriScheme += (_, args) => args.Cancel = true;
            core.NavigationStarting += (_, args) =>
            {
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) && IsExtensionPage(target))
                    return;

                args.Cancel = true;
                if (args.IsUserInitiated && target?.Scheme is "http" or "https")
                    OpenExternalLink(target);
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess)
                    StatusText.Text = $"{extensionName} aberto em uma janela pop-up";
                else if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    ShowNotice($"O WebView2 não conseguiu carregar a interface de {extensionName}.",
                        $"NavigationFailed={args.WebErrorStatus}");
            };
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (!Uri.TryCreate(args.OriginalSourceFrameInfo?.Source, UriKind.Absolute, out var initiator) ||
                    !IsExtensionPage(initiator) ||
                    !Uri.TryCreate(args.Uri, UriKind.Absolute, out var target))
                    return;

                if (IsExtensionPage(target))
                {
                    popup.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        if (popupClosed || viewStopped)
                            return;

                        try
                        {
                            if (!string.Equals(core.Source, target.AbsoluteUri, StringComparison.Ordinal))
                                core.Navigate(target.AbsoluteUri);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            ShowNotice($"Não foi possível abrir a próxima tela de {extensionName}.",
                                $"InternalNavigationFailed=0x{ex.HResult:X8}");
                        }
                    }));
                }
                else if (args.IsUserInitiated && target.Scheme is "http" or "https")
                    OpenExternalLink(target);
            };
            core.WindowCloseRequested += (_, _) =>
                ShowNotice($"{extensionName} encerrou sua interface. Feche esta janela e abra a extensão novamente pelo gerenciador.",
                    "WindowCloseRequested");
            core.ProcessFailed += (_, args) =>
            {
                if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    ShowNotice($"O motor WebView2 falhou ao exibir {extensionName}. Feche esta janela para voltar ao navegador.",
                        $"ProcessFailedKind={args.ProcessFailedKind}; Reason={args.Reason}; ExitCode={args.ExitCode}");
            };
            core.Navigate(uri.AbsoluteUri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (popup.IsVisible)
                ShowNotice($"Não foi possível iniciar a interface de {extensionName}.", $"InitializationFailed=0x{ex.HResult:X8}");
            else if (!popupClosed)
                StatusText.Text = $"Não foi possível abrir a janela de {extensionName}";
        }
    }

    private static List<string> ReadManifestPermissions(JsonElement manifest)
    {
        var permissions = new List<string>();
        foreach (var propertyName in new[] { "permissions", "host_permissions", "optional_permissions", "optional_host_permissions" })
        {
            if (!manifest.TryGetProperty(propertyName, out var values) || values.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var value in values.EnumerateArray())
                if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } permission && !permissions.Contains(permission, StringComparer.OrdinalIgnoreCase))
                    permissions.Add(permission);
        }
        return permissions;
    }
}
