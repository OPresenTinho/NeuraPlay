using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ultra_browser;

public partial class MainWindow : Window
{
    private const string StartPageUrl = "about:neura-home";
    private const string HistoryPageUrl = "about:neura-history";
    private const string FavoritesPageUrl = "about:neura-favorites";
    private const string RuntimeUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private readonly List<BrowserTab> _tabs = [];
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly SemaphoreSlim _vaultSyncLock = new(1, 1);
    private readonly SemaphoreSlim _adBlockExtensionLock = new(1, 1);
    private readonly string _dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeuraPlay");
    private readonly string _previousDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeuraNavegador");
    private readonly string _legacyDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UltraBrowser");
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Dictionary<int, ProcessPriorityClass> _originalPriorities = [];
    private List<FavoriteEntry> _favorites = [];
    private List<HistoryEntry> _history = [];
    private List<VaultCredential> _vaultPasswords = [];
    private List<VaultTombstone> _deletedFavorites = [];
    private List<VaultTombstone> _deletedPasswords = [];
    private CoreWebView2Environment? _environment;
    private string SessionPath => Path.Combine(_dataDirectory, "session.json");
    private string WebViewDataPath => Path.Combine(_dataDirectory, "Profile");
    private string LocalVaultPath => Path.Combine(_dataDirectory, "vault-local.npvault");
    private string MasterPasswordPath => Path.Combine(_dataDirectory, "vault-master.dpapi");
    private string DeviceIdPath => Path.Combine(_dataDirectory, "sync-device.id");
    private string SyncFolderPath => Path.Combine(_dataDirectory, "sync-folder.txt");
    private bool _ready;
    private bool _initializing;
    private bool _gamerMode;
    private bool _adBlockEnabled = true;
    private bool _adBlockIntegrationResolved;
    private bool _adBlockFallbackActive;
    private CoreWebView2BrowserExtension? _adBlockExtension;
    private bool _passwordAutosaveEnabled = true;
    private string? _masterPassword;
    private ContextMenu? _passwordSuggestionMenu;
    private string? _syncDirectory;
    private string _deviceId = "";
    private long _vaultChangeVersion;
    private bool _recovering;
    private bool _savePending;
    private bool _closeAfterSave;
    private bool _isCheckingForUpdates;
    private string _searchEngine = "Google";

    public MainWindow()
    {
        InitializeComponent();
        _sessionTimer.Tick += async (_, _) => await SaveSessionAsync();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            var previousSessionPath = Path.Combine(_previousDataDirectory, "session.json");
            var legacySessionPath = Path.Combine(_legacyDataDirectory, "session.json");
            var sessionPath = File.Exists(SessionPath) ? SessionPath : File.Exists(previousSessionPath) ? previousSessionPath : legacySessionPath;
            var session = await Task.Run(() => SessionStore.Load(sessionPath));
            _favorites = session.Favorites ?? [];
            _deletedFavorites = MergeTombstones(session.DeletedFavorites ?? []);
            _history = session.History ?? [];
            _adBlockEnabled = session.AdBlockEnabled;
            _passwordAutosaveEnabled = session.PasswordAutosaveEnabled;
            await LoadVaultStateAsync();
            var restoredTabs = 0;
            foreach (var savedTab in session.Tabs)
            {
                CreateTab(NormalizeSessionUrl(savedTab.Url), savedTab.Title, select: false);
                if (++restoredTabs % 16 == 0)
                    await Dispatcher.Yield(DispatcherPriority.Background);
            }

            if (_tabs.Count == 0)
                CreateTab(StartPageUrl, "Nova aba", select: false);

            Tabs.SelectedIndex = Math.Clamp(session.ActiveTabIndex, 0, _tabs.Count - 1);
            _gamerMode = session.GamerMode;
            _searchEngine = NormalizeSearchEngine(session.SearchEngine);
            _environment = await CreateBrowserEnvironmentAsync();
            SetUpdateStatus($"Versão {NeuraPlayUpdater.CurrentVersion.ToString(3)}", Color.FromRgb(127, 155, 181));
            _ready = true;
            _initializing = false;
            _sessionTimer.Start();
            UpdateGamerButton();
            UpdateAdBlockButton();
            UpdatePasswordSaveButton();
            UpdateSearchEngineButton();
            RefreshFavoritesBar();

            if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab activeTab)
            {
                ShowTab(activeTab);
                await EnsureTabLoadedAsync(activeTab);
            }

            if (_gamerMode)
                ApplyGamerPriority();
            StatusText.Text = $"{_tabs.Count} aba(s) restaurada(s)";
            RequestSave();
            if (_syncDirectory is not null && _masterPassword is not null)
                _ = SyncVaultAsync(showStatus: false);

            _ = CheckForUpdatesAsync();
        }
        catch (Exception ex)
        {
            _initializing = false;
            _ready = false;
            ShowRuntimeError(ex);
        }
    }

    private void CreateTab(string url, string title, bool select)
    {
        var titleBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? "Nova aba" : title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 150,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White
        };
        var closeButton = new Button
        {
            Content = "×",
            Padding = new Thickness(4, 0, 4, 1),
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 15,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(157, 167, 180)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "Fechar aba"
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(titleBlock);
        header.Children.Add(closeButton);

        var surface = new Grid { Background = new SolidColorBrush(Color.FromRgb(16, 18, 22)) };
        var tab = new BrowserTab
        {
            Item = new TabItem { Header = header, Tag = null, MinWidth = 140, MaxWidth = 230 },
            Surface = surface,
            TitleBlock = titleBlock,
            Url = string.IsNullOrWhiteSpace(url) ? StartPageUrl : url,
            Title = string.IsNullOrWhiteSpace(title) ? "Nova aba" : title
        };
        tab.Item.Tag = tab;
        closeButton.Click += (_, _) => CloseTab(tab);
        tab.Item.ToolTip = tab.Title;
        _tabs.Add(tab);
        Tabs.Items.Add(tab.Item);
        if (select || Tabs.SelectedIndex < 0)
            Tabs.SelectedItem = tab.Item;
    }

    private void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        DisposeTabWebView(tab);
        _tabs.RemoveAt(index);
        Tabs.Items.Remove(tab.Item);
        if (_tabs.Count == 0)
        {
            CreateTab(StartPageUrl, "Nova aba", select: true);
        }
        else if (Tabs.SelectedIndex < 0)
        {
            Tabs.SelectedIndex = Math.Clamp(index - 1, 0, _tabs.Count - 1);
        }
        RequestSave();
    }

    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;

        ShowTab(tab);
        UpdateAddressBar(tab);
        if (_ready)
            await EnsureTabLoadedAsync(tab);
        RequestSave();
    }

    private void ShowTab(BrowserTab tab)
    {
        BrowserSurface.Children.Clear();
        BrowserSurface.Children.Add(tab.Surface);
        UpdateAddressBar(tab);
        var displayTitle = tab.IsHistoryPage ? "Histórico" : tab.IsFavoritesPage ? "Favoritos" : tab.IsStartPage ? "Painel Neura Play" : tab.Title;
        Title = tab.IsInternalPage ? "Neura Play" : $"{displayTitle} — Neura Play";
        CaptionTitle.Text = displayTitle;
        UpdateFavoriteButton(tab);
        UpdatePasswordFillButton();
    }

    private async Task EnsureTabLoadedAsync(BrowserTab tab)
    {
        if (tab.WebView is not null || tab.IsLoading || _environment is null)
            return;

        tab.IsLoading = true;
        ShowTabPlaceholder(tab, "Preparando esta aba…", showRetry: false);
        var view = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        tab.WebView = view;
        tab.Surface.Children.Clear();
        tab.Surface.Children.Add(view);
        try
        {
            await view.EnsureCoreWebView2Async(_environment);
            view.CoreWebView2.Settings.IsZoomControlEnabled = true;
            view.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = true;
            view.CoreWebView2.Settings.IsWebMessageEnabled = true;
            view.CoreWebView2.Settings.IsPasswordAutosaveEnabled = _passwordAutosaveEnabled;
            view.CoreWebView2.Settings.IsGeneralAutofillEnabled = true;
            await ConfigureAdBlockingAsync(view.CoreWebView2);
            view.CoreWebView2.DocumentTitleChanged += (_, _) => UpdateTabTitle(tab, view.CoreWebView2.DocumentTitle);
            view.CoreWebView2.SourceChanged += (_, _) => OnSourceChanged(tab, view.CoreWebView2.Source);
            view.CoreWebView2.NavigationStarting += (_, args) => OnNavigationStarting(tab, args);
            view.CoreWebView2.NavigationCompleted += (_, args) => OnNavigationCompleted(tab, args);
            view.CoreWebView2.WebMessageReceived += (_, args) => OnWebMessageReceived(tab, args);
            view.CoreWebView2.NewWindowRequested += (_, args) => OnNewWindowRequested(args);
            view.CoreWebView2.ProcessFailed += (_, args) => OnProcessFailed(tab, args);

            if (tab.IsStartPage)
            {
                tab.LastInternalUrl = StartPageUrl;
                view.CoreWebView2.NavigateToString(CreateStartPageHtml());
            }
            else if (tab.IsHistoryPage)
            {
                tab.LastInternalUrl = HistoryPageUrl;
                view.CoreWebView2.NavigateToString(CreateHistoryPageHtml());
            }
            else if (tab.IsFavoritesPage)
            {
                tab.LastInternalUrl = FavoritesPageUrl;
                view.CoreWebView2.NavigateToString(CreateFavoritesPageHtml());
            }
            else
                view.CoreWebView2.Navigate(NormalizeSavedAddress(tab.Url));

            tab.RecoveryAttempts = 0;
        }
        catch (Exception ex)
        {
            tab.WebView = null;
            try { view.Dispose(); } catch { }
            ShowTabPlaceholder(tab, $"Não foi possível abrir esta aba.\n{ex.Message}", showRetry: true);
            StatusText.Text = "Falha ao iniciar o motor WebView2";
        }
        finally
        {
            tab.IsLoading = false;
        }
    }

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_passwordSuggestionMenu?.IsOpen == true)
            _passwordSuggestionMenu.IsOpen = false;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file")
        {
            tab.Url = uri.AbsoluteUri;
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                AddressBox.Text = uri.AbsoluteUri;
            RequestSave();
        }
        else if (args.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) && tab.LastInternalUrl is not null)
        {
            tab.Url = tab.LastInternalUrl;
            UpdateAddressBar(tab);
        }

        if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
        {
            LoadProgress.IsIndeterminate = true;
            StatusText.Text = "Carregando…";
            UpdatePasswordFillButton();
        }
    }

    private void OnWebMessageReceived(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (tab.IsHistoryPage && string.Equals(args.WebMessageAsJson, "\"clear-history\"", StringComparison.Ordinal))
        {
            ClearHistoryFromPage();
            return;
        }

        if (!ReferenceEquals(Tabs.SelectedItem, tab.Item) || tab.WebView is null)
            return;

        string message;
        try { message = args.TryGetWebMessageAsString(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }
        try
        {
            using var document = JsonDocument.Parse(message);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("kind", out var kind) ||
                kind.ValueKind != JsonValueKind.String || kind.GetString() != "neura-password-focus")
                return;
        }
        catch (JsonException) { return; }

        var sourceOrigin = GetHttpsOrigin(args.Source);
        var currentOrigin = GetHttpsOrigin(tab.WebView.CoreWebView2.Source);
        if (sourceOrigin is null || !string.Equals(sourceOrigin, currentOrigin, StringComparison.OrdinalIgnoreCase))
            return;

        if (_masterPassword is null)
        {
            if (HasVaultToUnlock())
                StatusText.Text = "Clique na chave da barra para desbloquear o cofre e preencher a senha";
            return;
        }

        ShowPasswordSuggestions(tab, sourceOrigin);
    }

    private async Task InstallPasswordSuggestionListenerAsync(BrowserTab tab)
    {
        var webView = tab.WebView;
        if (webView is null || GetHttpsOrigin(webView.CoreWebView2.Source) is null)
            return;
        try { await webView.CoreWebView2.ExecuteScriptAsync(PasswordFocusListenerScript); }
        catch (Exception) { /* The page may have navigated or closed while the listener was being installed. */ }
    }

    private void PasswordFill_Click(object sender, RoutedEventArgs e) => _ = OpenPasswordSuggestionsAsync();

    private async Task OpenPasswordSuggestionsAsync()
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;
        var origin = GetHttpsOrigin(tab.WebView?.CoreWebView2.Source ?? tab.Url);
        if (origin is null)
        {
            StatusText.Text = "O Cofre só preenche senhas em sites HTTPS";
            return;
        }
        if (!await EnsureVaultUnlockedAsync())
            return;
        UpdatePasswordFillButton();
        ShowPasswordSuggestions(tab, origin);
    }

    private void ShowPasswordSuggestions(BrowserTab tab, string origin)
    {
        if (_passwordSuggestionMenu?.IsOpen == true)
            return;
        var credentials = FindVaultCredentialsForOrigin(origin);
        if (credentials.Count == 0)
        {
            StatusText.Text = $"O Cofre não tem senhas salvas para {origin}";
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = PasswordFillButton,
            Placement = PlacementMode.Bottom,
            Background = new SolidColorBrush(Color.FromRgb(12, 27, 45)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(29, 56, 85)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5)
        };
        foreach (var credential in credentials)
        {
            var item = new MenuItem
            {
                Header = credential.DisplayLabel,
                ToolTip = $"Preencher esta conta em {origin}",
                Foreground = Brushes.White,
                Padding = new Thickness(10, 7, 10, 7)
            };
            item.Click += async (_, _) => await FillVaultCredentialAsync(tab, credential, origin);
            menu.Items.Add(item);
        }
        _passwordSuggestionMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_passwordSuggestionMenu, menu))
                _passwordSuggestionMenu = null;
        };
        menu.IsOpen = true;
    }

    private async Task FillVaultCredentialAsync(BrowserTab tab, VaultCredential selectedCredential, string expectedOrigin)
    {
        var webView = tab.WebView;
        if (webView is null || !ReferenceEquals(Tabs.SelectedItem, tab.Item))
            return;
        var currentOrigin = GetHttpsOrigin(webView.CoreWebView2.Source);
        if (!string.Equals(currentOrigin, expectedOrigin, StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "A página mudou; escolha uma senha novamente no site correto";
            return;
        }

        var credential = FindVaultCredentialsForOrigin(expectedOrigin)
            .FirstOrDefault(item => string.Equals(PasswordKey(item), PasswordKey(selectedCredential), StringComparison.OrdinalIgnoreCase));
        if (credential is null)
        {
            StatusText.Text = "Essa senha não está mais no cofre";
            return;
        }

        var payload = JsonSerializer.Serialize(new { username = credential.Username, password = credential.Password });
        var script = PasswordFillScript.Replace("__CREDENTIALS__", payload, StringComparison.Ordinal);
        try
        {
            var rawResult = await webView.CoreWebView2.ExecuteScriptAsync(script);
            var result = JsonSerializer.Deserialize<string>(rawResult);
            StatusText.Text = result switch
            {
                "filled" => "Usuário e senha preenchidos; confira os dados antes de entrar",
                "password-only" => "Senha preenchida; não encontrei o campo de usuário",
                _ => "Não encontrei um campo de senha visível nesta página"
            };
        }
        catch (Exception)
        {
            StatusText.Text = "Não foi possível preencher esta página; tente novamente após ela carregar";
        }
    }

    private void UpdatePasswordFillButton()
    {
        if (PasswordFillButton is null)
            return;
        var tab = (Tabs.SelectedItem as TabItem)?.Tag as BrowserTab;
        var origin = GetHttpsOrigin(tab?.WebView?.CoreWebView2.Source ?? tab?.Url);
        if (origin is null)
        {
            PasswordFillButton.IsEnabled = false;
            PasswordFillButton.ToolTip = "O preenchimento do Cofre está disponível em sites HTTPS";
            return;
        }

        var matches = FindVaultCredentialsForOrigin(origin);
        var vaultAvailable = HasVaultToUnlock();
        PasswordFillButton.IsEnabled = matches.Count > 0 || vaultAvailable;
        PasswordFillButton.ToolTip = matches.Count > 0
            ? $"Preencher {matches.Count} conta(s) salva(s) para {origin}"
            : vaultAvailable ? "Desbloquear e procurar senhas deste site no Cofre Neura" : "Nenhuma senha salva para este site";
    }

    private bool HasVaultToUnlock() => _vaultPasswords.Count > 0 || File.Exists(LocalVaultPath) || !string.IsNullOrWhiteSpace(_syncDirectory);

    private List<VaultCredential> FindVaultCredentialsForOrigin(string origin) => _vaultPasswords
        .Where(item => string.Equals(GetHttpsOrigin(item.Site), origin, StringComparison.OrdinalIgnoreCase))
        .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static string? GetHttpsOrigin(string? address)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
               string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;
    }

    private void ClearHistoryFromPage()
    {
        if (_history.Count == 0)
        {
            StatusText.Text = "O histórico já está vazio";
            return;
        }

        var result = MessageBox.Show(
            this,
            $"Apagar os {_history.Count} itens do histórico? Esta ação não pode ser desfeita.",
            "Limpar histórico",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes)
            return;

        _history.Clear();
        RequestSave();
        foreach (var historyTab in _tabs.Where(item => item.IsHistoryPage && item.WebView is not null))
        {
            historyTab.LastInternalUrl = HistoryPageUrl;
            historyTab.WebView!.CoreWebView2.NavigateToString(CreateHistoryPageHtml());
        }
        StatusText.Text = "Histórico apagado";
    }

    private const string PasswordFocusListenerScript = """
        (() => {
          if (window.__neuraPasswordFocusListener) return;
          window.__neuraPasswordFocusListener = true;
          document.addEventListener('focusin', event => {
            const input = event.target;
            if (!(input instanceof HTMLInputElement)) return;
            const hints = [input.autocomplete, input.name, input.id, input.placeholder, input.type].join(' ').toLowerCase();
            const userField = /username|user|email|login|cpf|account|identity/.test(hints);
            if (input.type !== 'password' && !userField) return;
            try { window.chrome.webview.postMessage(JSON.stringify({ kind: 'neura-password-focus' })); } catch {}
          }, true);
        })();
        """;

    private const string PasswordFillScript = """
        (() => {
          const credential = __CREDENTIALS__;
          const passwordFields = Array.from(document.querySelectorAll('input[type="password"]'))
            .filter(input => !input.disabled && input.getClientRects().length > 0);
          if (passwordFields.length === 0) return 'missing-password';
          const passwordField = passwordFields[0];
          const scope = passwordField.form || document;
          const inputs = Array.from(scope.querySelectorAll('input'))
            .filter(input => input !== passwordField && !input.disabled && input.getClientRects().length > 0 &&
              ['text', 'email', 'tel', 'search'].includes(input.type));
          const usernameField = inputs.find(input => input.autocomplete.toLowerCase().includes('username')) ||
            inputs.find(input => /username|user|email|login|cpf|account|identity/.test(
              [input.name, input.id, input.placeholder, input.type, input.autocomplete].join(' ').toLowerCase())) ||
            inputs.filter(input => input.compareDocumentPosition(passwordField) & Node.DOCUMENT_POSITION_FOLLOWING).slice(-1)[0];
          const setValue = (input, value) => {
            const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
            if (setter) setter.call(input, value); else input.value = value;
            input.dispatchEvent(new Event('input', { bubbles: true }));
            input.dispatchEvent(new Event('change', { bubbles: true }));
          };
          if (credential.username && usernameField) setValue(usernameField, credential.username);
          setValue(passwordField, credential.password);
          return credential.username && usernameField ? 'filled' : 'password-only';
        })()
        """;

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess)
            StatusText.Text = $"Navegação interrompida: {args.WebErrorStatus}";
        else
        {
            tab.RecoveryAttempts = 0;
            AddHistoryEntry(tab);
            _ = InstallPasswordSuggestionListenerAsync(tab);
            if (_gamerMode)
                ApplyGamerPriority();
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                StatusText.Text = "Pronto";
        }

        if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
            LoadProgress.IsIndeterminate = false;
        if (tab.WebView is not null)
            UpdateTabTitle(tab, tab.WebView.CoreWebView2.DocumentTitle);
        RequestSave();
    }

    private void OnSourceChanged(BrowserTab tab, string source)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file")
            tab.Url = uri.AbsoluteUri;
        else if (source.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) && tab.LastInternalUrl is not null)
            tab.Url = tab.LastInternalUrl;
        UpdateAddressBar(tab);
        UpdateFavoriteButton(tab);
        UpdatePasswordFillButton();
        RequestSave();
    }

    private void OnNewWindowRequested(CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (!string.IsNullOrWhiteSpace(args.Uri))
            CreateTab(args.Uri, "Carregando…", select: true);
    }

    private void OnProcessFailed(BrowserTab tab, CoreWebView2ProcessFailedEventArgs args)
    {
        if (_recovering)
            return;

        if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited ||
            args.ProcessFailedKind == CoreWebView2ProcessFailedKind.UtilityProcessExited)
        {
            StatusText.Text = "O WebView2 reiniciou um processo auxiliar";
            return;
        }

        if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
        {
            tab.RecoveryAttempts++;
            StatusText.Text = $"Aba interrompida; tentando recuperar ({tab.RecoveryAttempts})…";
            try
            {
                tab.WebView?.CoreWebView2.Reload();
                return;
            }
            catch
            {
                _ = RecreateTabAfterFailureAsync(tab);
                return;
            }
        }

        if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            _ = RecreateAllTabsAfterBrowserFailureAsync();
    }

    private async Task RecreateTabAfterFailureAsync(BrowserTab tab)
    {
        if (tab.RecoveryAttempts > 3)
        {
            ShowTabPlaceholder(tab, "Esta página falhou repetidamente.", showRetry: true);
            return;
        }

        DisposeTabWebView(tab);
        await EnsureTabLoadedAsync(tab);
    }

    private async Task RecreateAllTabsAfterBrowserFailureAsync()
    {
        if (_recovering)
            return;
        _recovering = true;
        StatusText.Text = "O motor do navegador falhou; recuperando abas…";
        try
        {
            foreach (var tab in _tabs)
                DisposeTabWebView(tab);

            _environment = await CreateBrowserEnvironmentAsync();
            if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab activeTab)
                await EnsureTabLoadedAsync(activeTab);
            StatusText.Text = "Abas recuperadas após falha do motor";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Falha ao recuperar: {ex.Message}";
            ShowRuntimeError(ex);
        }
        finally
        {
            _recovering = false;
        }
    }

    private void DisposeTabWebView(BrowserTab tab)
    {
        if (tab.WebView is null)
            return;
        try { tab.WebView.Dispose(); } catch { }
        tab.WebView = null;
        tab.IsLoading = false;
        tab.Surface.Children.Clear();
        if (tab.IsStartPage)
            ShowTabPlaceholder(tab, "Página inicial", showRetry: false);
        else
            ShowTabPlaceholder(tab, "Aba pronta para restaurar", showRetry: false);
    }

    private void ShowTabPlaceholder(BrowserTab tab, string message, bool showRetry)
    {
        tab.Surface.Children.Clear();
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 440 };
        panel.Children.Add(new TextBlock { Text = "NEURA PLAY", Foreground = new SolidColorBrush(Color.FromRgb(100, 191, 255)), FontSize = 14, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) });
        panel.Children.Add(new TextBlock { Text = message, Foreground = new SolidColorBrush(Color.FromRgb(172, 182, 196)), FontSize = 14, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        if (showRetry)
        {
            var retry = new Button { Content = "Tentar novamente", Padding = new Thickness(16, 8, 16, 8), HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Color.FromRgb(47, 103, 161)), Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            retry.Click += async (_, _) => await EnsureTabLoadedAsync(tab);
            panel.Children.Add(retry);
        }
        tab.Surface.Children.Add(panel);
    }

    private void ShowRuntimeError(Exception ex)
    {
        StatusText.Text = "WebView2 indisponível";
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 520 };
        panel.Children.Add(new TextBlock { Text = "O runtime WebView2 não iniciou", Foreground = Brushes.White, FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(new TextBlock { Text = "Instale o Microsoft Edge WebView2 Runtime e abra o Neura Play novamente. Suas abas continuam salvas.", Foreground = new SolidColorBrush(Color.FromRgb(172, 182, 196)), FontSize = 14, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) });
        var install = new Button { Content = "Abrir página do WebView2 Runtime", Padding = new Thickness(16, 9, 16, 9), HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Color.FromRgb(47, 103, 161)), Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
        install.Click += (_, _) => Process.Start(new ProcessStartInfo(RuntimeUrl) { UseShellExecute = true });
        panel.Children.Add(install);
        panel.Children.Add(new TextBlock { Text = ex.Message, Foreground = new SolidColorBrush(Color.FromRgb(113, 124, 140)), FontSize = 11, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) });
        BrowserSurface.Children.Clear();
        BrowserSurface.Children.Add(panel);
    }

    private void UpdateTabTitle(BrowserTab tab, string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;
        tab.Title = title;
        tab.TitleBlock.Text = title;
        tab.Item.ToolTip = title;
        if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
        {
            Title = tab.IsInternalPage ? "Neura Play" : $"{title} — Neura Play";
            CaptionTitle.Text = title;
        }
        RequestSave();
    }

    private void UpdateAddressBar(BrowserTab tab)
    {
        if (!ReferenceEquals(Tabs.SelectedItem, tab.Item))
            return;
        var text = tab.IsInternalPage ? "" : tab.Url;
        if (AddressBox.Text != text)
            AddressBox.Text = text;
        UpdatePasswordFillButton();
    }

    private void NewTab_Click(object sender, RoutedEventArgs e) => CreateTab(StartPageUrl, "Nova aba", select: true);

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab)
        {
            tab.Url = StartPageUrl;
            tab.LastInternalUrl = StartPageUrl;
            tab.Title = "Painel Neura Play";
            tab.TitleBlock.Text = tab.Title;
            tab.Item.ToolTip = tab.Title;
            Title = "Neura Play";
            CaptionTitle.Text = tab.Title;
            if (tab.WebView is null)
                _ = EnsureTabLoadedAsync(tab);
            else
                tab.WebView.CoreWebView2.NavigateToString(CreateStartPageHtml());
            UpdateAddressBar(tab);
            UpdateFavoriteButton(tab);
            RequestSave();
        }
    }

    private void History_Click(object sender, RoutedEventArgs e) => OpenInternalPage(HistoryPageUrl, "Histórico", CreateHistoryPageHtml());

    private void Favorites_Click(object sender, RoutedEventArgs e) => OpenInternalPage(FavoritesPageUrl, "Favoritos", CreateFavoritesPageHtml());

    private async void OpenInternalPage(string pageUrl, string title, string html)
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;
        tab.Url = pageUrl;
        tab.LastInternalUrl = pageUrl;
        tab.Title = title;
        tab.TitleBlock.Text = title;
        tab.Item.ToolTip = title;
        Title = "Neura Play";
        CaptionTitle.Text = title;
        UpdateAddressBar(tab);
        UpdateFavoriteButton(tab);
        if (tab.WebView is null)
            await EnsureTabLoadedAsync(tab);
        else
            tab.WebView.CoreWebView2.NavigateToString(html);
        RequestSave();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveWebView is { } view && view.CoreWebView2.CanGoBack)
            view.CoreWebView2.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveWebView is { } view && view.CoreWebView2.CanGoForward)
            view.CoreWebView2.GoForward();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveWebView is { } view)
            view.CoreWebView2.Reload();
    }

    private void Favorite_Click(object sender, RoutedEventArgs e) => ToggleFavorite();

    private void ToggleFavorite()
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab || !IsWebAddress(tab.Url))
        {
            StatusText.Text = "Abra uma página para adicioná-la aos favoritos";
            return;
        }

        var favorite = _favorites.FirstOrDefault(item => string.Equals(item.Url, tab.Url, StringComparison.OrdinalIgnoreCase));
        if (favorite is not null)
        {
            _favorites.Remove(favorite);
            _deletedFavorites = MergeTombstones(_deletedFavorites, [new VaultTombstone { Key = FavoriteKey(favorite.Url), RemovedAt = DateTime.UtcNow }]);
            StatusText.Text = "Página removida dos favoritos";
        }
        else
        {
            _favorites.Add(new FavoriteEntry { Url = tab.Url, Title = string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title, AddedAt = DateTime.UtcNow });
            StatusText.Text = "Página salva nos favoritos";
        }

        RefreshFavoritesBar();
        UpdateFavoriteButton(tab);
        if (tab.IsFavoritesPage && tab.WebView is not null)
            tab.WebView.CoreWebView2.NavigateToString(CreateFavoritesPageHtml());
        _vaultChangeVersion++;
        RequestSave();
        QueueCloudSync();
    }

    private void UpdateFavoriteButton(BrowserTab tab)
    {
        if (!ReferenceEquals(Tabs.SelectedItem, tab.Item))
            return;
        var isFavorite = IsWebAddress(tab.Url) && _favorites.Any(item => string.Equals(item.Url, tab.Url, StringComparison.OrdinalIgnoreCase));
        FavoriteButton.Content = isFavorite ? "★" : "☆";
        FavoriteButton.Foreground = isFavorite ? new SolidColorBrush(Color.FromRgb(103, 198, 255)) : new SolidColorBrush(Color.FromRgb(139, 166, 192));
        FavoriteButton.ToolTip = isFavorite ? "Remover dos favoritos (Ctrl+D)" : "Salvar página nos favoritos (Ctrl+D)";
    }

    private void RefreshFavoritesBar()
    {
        FavoritesBar.Children.Clear();
        if (_favorites.Count == 0)
        {
            FavoritesBar.Children.Add(new TextBlock { Text = "☆  Salve páginas nos favoritos com Ctrl+D", Foreground = new SolidColorBrush(Color.FromRgb(100, 123, 145)), FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) });
            return;
        }

        foreach (var favorite in _favorites)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = "★", Foreground = new SolidColorBrush(Color.FromRgb(85, 177, 235)), FontSize = 12, Margin = new Thickness(0, 0, 6, 0) });
            content.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(favorite.Title) ? favorite.Url : favorite.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 145, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(192, 208, 224)) });
            var button = new Button { Content = content, Style = (Style)FindResource("ChromeButton"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(2, 2, 2, 2), ToolTip = favorite.Url, Tag = favorite.Url };
            button.Click += (_, _) => NavigateAddress(favorite.Url);
            FavoritesBar.Children.Add(button);
        }
    }

    private static bool IsWebAddress(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private void AddHistoryEntry(BrowserTab tab)
    {
        if (!IsWebAddress(tab.Url))
            return;
        var title = tab.WebView?.CoreWebView2.DocumentTitle;
        _history.Insert(0, new HistoryEntry
        {
            Url = tab.Url,
            Title = string.IsNullOrWhiteSpace(title) ? tab.Url : title,
            VisitedAt = DateTime.Now
        });
        if (_history.Count > 5000)
            _history.RemoveRange(5000, _history.Count - 5000);
        RequestSave();
    }

    private void Gamer_Click(object sender, RoutedEventArgs e) => SetGamerMode(!_gamerMode);

    private async void AdBlock_Click(object sender, RoutedEventArgs e)
    {
        _adBlockEnabled = !_adBlockEnabled;

        if (!_adBlockIntegrationResolved)
        {
            UpdateAdBlockButton();
            StatusText.Text = "Preparando os filtros de anúncios…";
            RequestSave();
            return;
        }

        if (_adBlockExtension is not null)
        {
            try
            {
                await _adBlockExtension.EnableAsync(_adBlockEnabled);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"Não foi possível alternar o bloqueador avançado: {ex}");
                _adBlockExtension = null;
                _adBlockFallbackActive = true;
                foreach (var tab in _tabs)
                {
                    if (tab.WebView is not null)
                        ConfigureAdBlocking(tab.WebView.CoreWebView2, _adBlockEnabled);
                }
            }
        }
        else if (_adBlockFallbackActive)
        {
            foreach (var tab in _tabs)
            {
                if (tab.WebView is not null)
                    ConfigureAdBlocking(tab.WebView.CoreWebView2, _adBlockEnabled);
            }
        }

        UpdateAdBlockButton();
        StatusText.Text = _adBlockEnabled
            ? "Bloqueador ligado. Recarregue páginas abertas para aplicar em tudo."
            : "Bloqueio de anúncios desligado";
        RequestSave();
    }

    private async Task ConfigureAdBlockingAsync(CoreWebView2 core)
    {
        await _adBlockExtensionLock.WaitAsync();
        try
        {
            if (_adBlockExtension is not null)
                return;
            if (_adBlockIntegrationResolved)
            {
                if (_adBlockFallbackActive)
                    ConfigureAdBlocking(core, _adBlockEnabled);
                return;
            }

            try
            {
                var extensionPath = AdBlockRules.EnsureBundledExtension(_dataDirectory, out var refreshed);
                var installedExtensions = await core.Profile.GetBrowserExtensionsAsync();
                var extension = installedExtensions.FirstOrDefault(item =>
                    string.Equals(item.Name, AdBlockRules.ExtensionDisplayName, StringComparison.OrdinalIgnoreCase));
                if (refreshed && extension is not null)
                {
                    await extension.RemoveAsync();
                    extension = null;
                }
                extension ??= await core.Profile.AddBrowserExtensionAsync(extensionPath);
                await extension.EnableAsync(_adBlockEnabled);
                _adBlockExtension = extension;
                _adBlockIntegrationResolved = true;
                _adBlockFallbackActive = false;
                UpdateAdBlockButton();
                StatusText.Text = _adBlockEnabled ? "uBlock Origin Lite ativo" : "Bloqueio de anúncios desligado";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"O filtro avançado não ficou disponível: {ex}");
                _adBlockIntegrationResolved = true;
                _adBlockFallbackActive = true;
                ConfigureAdBlocking(core, _adBlockEnabled);
                UpdateAdBlockButton();
                StatusText.Text = "Filtro avançado indisponível; usando a lista local básica";
            }
        }
        finally
        {
            _adBlockExtensionLock.Release();
        }
    }

    private async Task<CoreWebView2Environment> CreateBrowserEnvironmentAsync()
    {
        var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true };
        return await CoreWebView2Environment.CreateAsync(null, WebViewDataPath, options);
    }

    private static void ConfigureAdBlocking(CoreWebView2 core, bool enabled)
    {
        foreach (var filter in AdBlockRules.RequestFilters)
        {
            if (enabled)
                core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.Document);
            else
                core.RemoveWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.Document);
        }

        core.WebResourceRequested -= OnAdBlockWebResourceRequested;
        if (enabled)
            core.WebResourceRequested += OnAdBlockWebResourceRequested;
    }

    private static void OnAdBlockWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (sender is not CoreWebView2 core || !AdBlockRules.ShouldBlock(args.Request.Uri))
            return;
        args.Response = core.Environment.CreateWebResourceResponse(Stream.Null, 204, "No Content", "");
    }

    private void UpdateAdBlockButton()
    {
        AdBlockLabel.Text = _adBlockEnabled ? "Bloqueador: ON" : "Bloqueador: OFF";
        AdBlockLabel.Foreground = _adBlockEnabled
            ? new SolidColorBrush(Color.FromRgb(112, 210, 163))
            : new SolidColorBrush(Color.FromRgb(184, 201, 218));
        AdBlockDescription.Text = !_adBlockIntegrationResolved
            ? "Carregando listas de anúncios…"
            : _adBlockExtension is not null
                ? _adBlockEnabled ? "Filtros uBlock Lite e EasyList ativos." : "Filtros de anúncios pausados."
                : _adBlockEnabled ? "Lista local básica ativa (modo compatível)." : "Anúncios serão carregados normalmente.";
        AdBlockButton.ToolTip = _adBlockExtension is not null
            ? "Bloqueio integrado com uBlock Origin Lite, EasyList, EasyPrivacy e regras de privacidade. As listas acompanham os lançamentos do Neura Play. Anúncios servidos pelo próprio site ainda podem passar; vídeos de recompensa podem ser afetados."
            : "Ative ou desative o bloqueio básico local. Alguns anúncios integrados ao site ainda podem aparecer; vídeos de recompensa podem ser afetados.";
    }

    private void QueueCloudSync()
    {
        if (_masterPassword is not null)
            _ = SyncVaultAsync(showStatus: false);
    }

    private void PasswordAutosave_Click(object sender, RoutedEventArgs e)
    {
        _passwordAutosaveEnabled = !_passwordAutosaveEnabled;
        foreach (var tab in _tabs)
        {
            if (tab.WebView is not null)
                tab.WebView.CoreWebView2.Settings.IsPasswordAutosaveEnabled = _passwordAutosaveEnabled;
        }
        UpdatePasswordSaveButton();
        StatusText.Text = _passwordAutosaveEnabled
            ? "O WebView2 pode perguntar se você deseja salvar senhas neste PC"
            : "Novas senhas não serão salvas pelo Neura Play";
        RequestSave();
    }

    private void UpdatePasswordSaveButton()
    {
        PasswordSaveLabel.Text = _passwordAutosaveEnabled ? "Senhas neste PC: ON" : "Senhas neste PC: OFF";
        PasswordSaveLabel.Foreground = _passwordAutosaveEnabled
            ? new SolidColorBrush(Color.FromRgb(112, 210, 163))
            : new SolidColorBrush(Color.FromRgb(184, 201, 218));
    }

    private async Task LoadVaultStateAsync()
    {
        _deviceId = File.Exists(DeviceIdPath) ? File.ReadAllText(DeviceIdPath).Trim() : Guid.NewGuid().ToString("N");
        if (!Guid.TryParseExact(_deviceId, "N", out _))
        {
            _deviceId = Guid.NewGuid().ToString("N");
            File.WriteAllText(DeviceIdPath, _deviceId, Encoding.UTF8);
        }
        else if (!File.Exists(DeviceIdPath))
            File.WriteAllText(DeviceIdPath, _deviceId, Encoding.UTF8);

        if (File.Exists(SyncFolderPath))
        {
            var folder = File.ReadAllText(SyncFolderPath).Trim();
            if (folder.Length > 0)
                _syncDirectory = folder;
        }

        try
        {
            _masterPassword = ReadCachedMasterPassword();
            if (_masterPassword is not null && File.Exists(LocalVaultPath))
            {
                var localVault = await CloudVaultStore.LoadAsync(LocalVaultPath, _masterPassword);
                MergeVaultPayload(localVault);
            }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or InvalidDataException or Win32Exception or JsonException)
        {
            _masterPassword = null;
            _vaultPasswords = [];
            StatusText.Text = "Cofre local bloqueado ou danificado; use Sincronizar Google Drive para desbloquear";
        }
    }

    private string? ReadCachedMasterPassword()
    {
        if (!File.Exists(MasterPasswordPath))
            return null;
        var protectedBytes = File.ReadAllBytes(MasterPasswordPath);
        var plainBytes = CloudVaultStore.UnprotectForCurrentWindowsUser(protectedBytes);
        try { return Encoding.UTF8.GetString(plainBytes); }
        finally { CryptographicOperations.ZeroMemory(plainBytes); }
    }

    private void CacheMasterPassword(string password)
    {
        var plainBytes = Encoding.UTF8.GetBytes(password);
        byte[]? protectedBytes = null;
        try
        {
            protectedBytes = CloudVaultStore.ProtectForCurrentWindowsUser(plainBytes);
            Directory.CreateDirectory(_dataDirectory);
            File.WriteAllBytes(MasterPasswordPath, protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            if (protectedBytes is not null) CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    private string? PromptVaultMasterPassword(bool creating)
    {
        var dialog = new Window
        {
            Title = creating ? "Criar cofre do Neura Play" : "Desbloquear cofre do Neura Play",
            Owner = this,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(8, 19, 33)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock
        {
            Text = creating
                ? "Crie uma senha mestra de pelo menos 12 caracteres. Use a mesma nos outros PCs. Se esquecê-la, o cofre criptografado não poderá ser recuperado."
                : "Digite a senha mestra do cofre. É a mesma senha nos outros PCs; ela não é enviada ao Drive.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(171, 190, 208)),
            Margin = new Thickness(0, 0, 0, 15)
        });
        var passwordBox = new PasswordBox { Padding = new Thickness(10, 8, 10, 8), FontSize = 14, Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(38, 74, 108)) };
        panel.Children.Add(passwordBox);
        PasswordBox? confirmationBox = null;
        if (creating)
        {
            confirmationBox = new PasswordBox { Padding = new Thickness(10, 8, 10, 8), FontSize = 14, Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(38, 74, 108)), Margin = new Thickness(0, 9, 0, 0) };
            confirmationBox.ToolTip = "Digite a senha mestra novamente";
            panel.Children.Add(confirmationBox);
        }
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(255, 130, 140)), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0) };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "Cancelar", Padding = new Thickness(13, 7, 13, 7), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var accept = new Button { Content = creating ? "Criar cofre" : "Desbloquear", Padding = new Thickness(13, 7, 13, 7), IsDefault = true, Background = new SolidColorBrush(Color.FromRgb(25, 112, 201)), Foreground = Brushes.White };
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        accept.Click += (_, _) =>
        {
            var password = passwordBox.Password;
            if (creating && password.Length < 12)
            {
                error.Text = "Escolha uma senha mestra com pelo menos 12 caracteres.";
                return;
            }
            if (creating && confirmationBox?.Password != password)
            {
                error.Text = "As duas senhas não coincidem.";
                return;
            }
            dialog.DialogResult = true;
        };
        passwordBox.Focus();
        return dialog.ShowDialog() == true ? passwordBox.Password : null;
    }

    private async Task<bool> EnsureVaultUnlockedAsync()
    {
        if (!string.IsNullOrEmpty(_masterPassword))
            return true;

        var cloudFiles = GetCloudVaultFiles();
        var hasExistingVault = File.Exists(LocalVaultPath) || cloudFiles.Count > 0;
        var password = PromptVaultMasterPassword(creating: !hasExistingVault);
        if (password is null)
            return false;

        CloudVaultPayload? verifiedPayload = null;
        if (hasExistingVault)
        {
            var candidates = new List<string>();
            if (File.Exists(LocalVaultPath)) candidates.Add(LocalVaultPath);
            candidates.AddRange(cloudFiles);
            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    verifiedPayload = await CloudVaultStore.LoadAsync(path, password);
                    break;
                }
                catch (CryptographicException) { }
                catch (InvalidDataException) { }
                catch (JsonException) { }
            }
            if (verifiedPayload is null)
            {
                MessageBox.Show(this, "A senha mestra não abriu nenhum cofre encontrado. Confira a senha ou verifique se o Drive terminou de sincronizar.", "Cofre bloqueado", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        _masterPassword = password;
        try
        {
            CacheMasterPassword(password);
            if (File.Exists(LocalVaultPath))
            {
                try
                {
                    var local = await CloudVaultStore.LoadAsync(LocalVaultPath, password);
                    MergeVaultPayload(local);
                }
                catch (Exception ex) when (verifiedPayload is not null && (ex is IOException or CryptographicException or InvalidDataException or JsonException))
                {
                    MergeVaultPayload(verifiedPayload);
                }
            }
            else if (verifiedPayload is not null)
            {
                MergeVaultPayload(verifiedPayload);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or InvalidDataException or Win32Exception or JsonException)
        {
            _masterPassword = null;
            MessageBox.Show(this, $"Não foi possível desbloquear o cofre: {ex.Message}", "Cofre", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private List<string> GetCloudVaultFiles()
    {
        if (_syncDirectory is null || !Directory.Exists(_syncDirectory))
            return [];
        return Directory.EnumerateFiles(_syncDirectory, "NeuraPlay-*.npvault", SearchOption.TopDirectoryOnly).ToList();
    }

    private void CloudSync_Click(object sender, RoutedEventArgs e) => _ = ConfigureAndSyncVaultAsync();

    private async Task ConfigureAndSyncVaultAsync()
    {
        if (_syncDirectory is null || !Directory.Exists(_syncDirectory))
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Escolha uma pasta dentro do Google Drive para computador",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Multiselect = false
            };
            if (dialog.ShowDialog(this) != true)
                return;
            _syncDirectory = dialog.FolderName;
            if (string.IsNullOrWhiteSpace(_syncDirectory) || !Directory.Exists(_syncDirectory))
            {
                _syncDirectory = null;
                MessageBox.Show(this, "Escolha uma pasta que já exista dentro do Google Drive para computador.", "Pasta de sincronização", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            await File.WriteAllTextAsync(SyncFolderPath, _syncDirectory, Encoding.UTF8);
        }

        if (!await EnsureVaultUnlockedAsync())
            return;
        await SyncVaultAsync(showStatus: true);
    }

    private async Task SyncVaultAsync(bool showStatus)
    {
        if (string.IsNullOrEmpty(_masterPassword))
            return;

        await _vaultSyncLock.WaitAsync();
        try
        {
            if (_syncDirectory is not null && !Directory.Exists(_syncDirectory))
                throw new DirectoryNotFoundException("A pasta do Google Drive não está disponível. Verifique se o Drive para computador está conectado.");

            while (true)
            {
                var changeVersion = _vaultChangeVersion;
                var payloads = new List<CloudVaultPayload>
                {
                    new()
                    {
                        DeviceId = _deviceId,
                        Favorites = _favorites.ToList(),
                        Passwords = _vaultPasswords.ToList(),
                        DeletedFavorites = _deletedFavorites.ToList(),
                        DeletedPasswords = _deletedPasswords.ToList()
                    }
                };
                var sources = new List<string>();
                if (File.Exists(LocalVaultPath)) sources.Add(LocalVaultPath);
                sources.AddRange(GetCloudVaultFiles());

                foreach (var source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
                    payloads.Add(await CloudVaultStore.LoadAsync(source, _masterPassword));

                var merged = CloudVaultStore.MergePayloads(_deviceId, payloads);
                await CloudVaultStore.SaveAsync(LocalVaultPath, merged, _masterPassword);
                if (_syncDirectory is not null)
                {
                    var remotePath = Path.Combine(_syncDirectory, $"NeuraPlay-{_deviceId}.npvault");
                    await CloudVaultStore.SaveAsync(remotePath, merged, _masterPassword);
                }

                // If the user changed data while encryption or Drive I/O was in progress,
                // take a fresh snapshot before publishing the merged state.
                if (changeVersion != _vaultChangeVersion)
                    continue;

                _favorites = merged.Favorites;
                _vaultPasswords = merged.Passwords;
                _deletedFavorites = merged.DeletedFavorites;
                _deletedPasswords = merged.DeletedPasswords;
                UpdatePasswordFillButton();
                if (_ready)
                {
                    RefreshFavoritesBar();
                    if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab)
                        UpdateFavoriteButton(tab);
                    RequestSave();
                }
                if (showStatus)
                    StatusText.Text = _syncDirectory is null
                        ? $"Cofre local salvo · {merged.Passwords.Count} senhas"
                        : $"Cofre criptografado gravado na pasta Drive · {merged.Favorites.Count} favoritos, {merged.Passwords.Count} senhas";
                break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or JsonException or Win32Exception)
        {
            if (showStatus)
                StatusText.Text = $"Falha ao sincronizar o cofre: {ex.Message}";
        }
        finally
        {
            _vaultSyncLock.Release();
        }
    }

    private static List<FavoriteEntry> MergeFavorites(params IEnumerable<FavoriteEntry>[] lists) => lists
        .SelectMany(list => list)
        .Where(item => !string.IsNullOrWhiteSpace(item.Url))
        .GroupBy(item => item.Url.Trim(), StringComparer.OrdinalIgnoreCase)
        .Select(group => group.OrderByDescending(item => item.AddedAt).First())
        .OrderByDescending(item => item.AddedAt)
        .ToList();

    private void MergeVaultPayload(CloudVaultPayload payload)
    {
        var merged = CloudVaultStore.MergePayloads(_deviceId, [new CloudVaultPayload
        {
            Favorites = _favorites.ToList(),
            Passwords = _vaultPasswords.ToList(),
            DeletedFavorites = _deletedFavorites.ToList(),
            DeletedPasswords = _deletedPasswords.ToList()
        }, payload]);
        _favorites = merged.Favorites;
        _vaultPasswords = merged.Passwords;
        _deletedFavorites = merged.DeletedFavorites;
        _deletedPasswords = merged.DeletedPasswords;
        UpdatePasswordFillButton();
    }

    private static string FavoriteKey(string url) => url.Trim().ToLowerInvariant();

    private static string PasswordKey(VaultCredential item) => $"{item.Site.Trim().ToLowerInvariant()}\0{item.Username.Trim().ToLowerInvariant()}";

    private static long UtcTicks(DateTime value) => (value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime()).Ticks;

    private static List<VaultTombstone> MergeTombstones(params IEnumerable<VaultTombstone>[] lists) => lists
        .SelectMany(list => list)
        .Where(item => !string.IsNullOrWhiteSpace(item.Key))
        .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => group.OrderByDescending(item => UtcTicks(item.RemovedAt)).First())
        .ToList();

    private static List<VaultCredential> MergePasswords(params IEnumerable<VaultCredential>[] lists) => lists
        .SelectMany(list => list)
        .Where(item => !string.IsNullOrWhiteSpace(item.Site) && !string.IsNullOrWhiteSpace(item.Password))
        .GroupBy(item => $"{item.Site.Trim().ToLowerInvariant()}\0{item.Username.Trim().ToLowerInvariant()}", StringComparer.Ordinal)
        .Select(group => group.OrderByDescending(item => item.UpdatedAt).First())
        .OrderBy(item => item.Site, StringComparer.OrdinalIgnoreCase)
        .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
        .ToList();

    private async void Vault_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsureVaultUnlockedAsync())
            return;
        if (_syncDirectory is not null)
            await SyncVaultAsync(showStatus: false);
        ShowVaultWindow();
    }

    private async void ImportPasswords_Click(object sender, RoutedEventArgs e) => await ImportChromeCsvAsync(this);

    private async Task ImportChromeCsvAsync(Window owner)
    {
        if (!await EnsureVaultUnlockedAsync())
            return;
        var warning = MessageBox.Show(owner,
            "O CSV exportado pelo Chrome contém senhas em texto legível. Escolha o arquivo de exportação correto; o Neura Play criptografa os dados ao salvar, mas não apaga o CSV original. Apague o CSV depois da importação.",
            "Importar senhas do Chrome", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (warning != MessageBoxResult.OK)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Selecione o CSV exportado pelo Chrome",
            Filter = "Arquivo CSV (*.csv)|*.csv|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        try
        {
            var csv = await File.ReadAllTextAsync(dialog.FileName, Encoding.UTF8);
            var imported = await Task.Run(() => CloudVaultStore.ParseChromeCsv(csv));
            if (imported.Count == 0)
            {
                MessageBox.Show(owner, "Não encontrei senhas válidas no CSV selecionado.", "Importar senhas", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _vaultPasswords = MergePasswords(_vaultPasswords, imported);
            _vaultChangeVersion++;
            await SyncVaultAsync(showStatus: true);
            if (owner is Window window && window.Title.Contains("Cofre", StringComparison.OrdinalIgnoreCase))
                window.Title = $"Cofre Neura Play · {_vaultPasswords.Count} senhas";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            MessageBox.Show(owner, $"Não foi possível importar esse arquivo: {ex.Message}", "Importar senhas", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowVaultWindow()
    {
        var window = new Window
        {
            Title = $"Cofre Neura Play · {_vaultPasswords.Count} senhas",
            Owner = this,
            Width = 760,
            Height = 540,
            MinWidth = 620,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var root = new DockPanel { Margin = new Thickness(18) };
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var list = new ListBox
        {
            Background = new SolidColorBrush(Color.FromRgb(7, 17, 28)),
            Foreground = new SolidColorBrush(Color.FromRgb(229, 239, 248)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(29, 56, 85)),
            BorderThickness = new Thickness(1),
            FontSize = 12,
            DisplayMemberPath = nameof(VaultCredential.DisplayLabel),
            ItemsSource = _vaultPasswords
        };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var copyUser = MakeVaultButton("Copiar usuário");
        var copyPassword = MakeVaultButton("Copiar senha");
        var remove = MakeVaultButton("Remover");
        copyUser.IsEnabled = copyPassword.IsEnabled = remove.IsEnabled = false;
        list.SelectionChanged += (_, _) => copyUser.IsEnabled = copyPassword.IsEnabled = remove.IsEnabled = list.SelectedItem is VaultCredential;
        copyUser.Click += (_, _) =>
        {
            if (list.SelectedItem is VaultCredential credential)
            {
                Clipboard.SetText(credential.Username);
                StatusText.Text = "Usuário copiado para a área de transferência";
            }
        };
        copyPassword.Click += (_, _) =>
        {
            if (list.SelectedItem is VaultCredential credential)
            {
                Clipboard.SetText(credential.Password);
                StatusText.Text = "Senha copiada para a área de transferência; cole apenas no site correto";
            }
        };
        remove.Click += async (_, _) =>
        {
            if (list.SelectedItem is not VaultCredential credential)
                return;
            _vaultPasswords.Remove(credential);
            _deletedPasswords = MergeTombstones(_deletedPasswords, [new VaultTombstone { Key = PasswordKey(credential), RemovedAt = DateTime.UtcNow }]);
            _vaultChangeVersion++;
            UpdatePasswordFillButton();
            list.ItemsSource = null;
            list.ItemsSource = _vaultPasswords;
            await SyncVaultAsync(showStatus: true);
        };
        footer.Children.Add(copyUser);
        footer.Children.Add(copyPassword);
        footer.Children.Add(remove);
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(footer);
        root.Children.Add(list);

        var import = MakeVaultButton("Importar CSV do Chrome");
        import.Click += async (_, _) =>
        {
            await ImportChromeCsvAsync(window);
            list.ItemsSource = null;
            list.ItemsSource = _vaultPasswords;
        };
        var add = MakeVaultButton("Adicionar senha");
        add.Click += async (_, _) =>
        {
            if (await AddVaultCredentialAsync(window))
            {
                list.ItemsSource = null;
                list.ItemsSource = _vaultPasswords;
                await SyncVaultAsync(showStatus: true);
            }
        };
        var sync = MakeVaultButton(_syncDirectory is null ? "Escolher pasta do Drive" : "Sincronizar agora");
        sync.Click += async (_, _) =>
        {
            if (_syncDirectory is null)
                await ConfigureAndSyncVaultAsync();
            else
                await SyncVaultAsync(showStatus: true);
            sync.Content = _syncDirectory is null ? "Escolher pasta do Drive" : "Sincronizar agora";
        };
        toolbar.Children.Add(add);
        toolbar.Children.Add(import);
        toolbar.Children.Add(sync);
        var info = new TextBlock
        {
            Text = "O cofre é criptografado com sua senha mestra antes de ir para o Drive. Use a mesma senha nos PCs; senhas esquecidas não podem ser recuperadas. O Drive para computador precisa sincronizar a pasta escolhida.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(124, 148, 171)),
            FontSize = 10,
            Margin = new Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(info, Dock.Bottom);
        // Keep the warning above the action row, where it remains visible at small window heights.
        root.Children.Add(info);
        window.Content = root;
        window.ShowDialog();
    }

    private static Button MakeVaultButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(11, 7, 11, 7),
        Margin = new Thickness(0, 0, 8, 6),
        Background = new SolidColorBrush(Color.FromRgb(12, 31, 51)),
        Foreground = new SolidColorBrush(Color.FromRgb(219, 234, 247)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(35, 72, 106)),
        Cursor = Cursors.Hand
    };

    private Task<bool> AddVaultCredentialAsync(Window owner)
    {
        var dialog = new Window
        {
            Title = "Adicionar senha ao cofre",
            Owner = owner,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(8, 19, 33)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        TextBox AddField(string label, string hint)
        {
            panel.Children.Add(new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(166, 190, 211)), FontSize = 11, Margin = new Thickness(0, 8, 0, 4) });
            var box = new TextBox { Text = hint, Padding = new Thickness(9, 7, 9, 7), Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)), Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)), BorderBrush = new SolidColorBrush(Color.FromRgb(38, 74, 108)) };
            panel.Children.Add(box);
            return box;
        }
        var site = AddField("Site (URL)", "https://example.com");
        var name = AddField("Nome (opcional)", "");
        var username = AddField("Usuário", "");
        panel.Children.Add(new TextBlock { Text = "Senha", Foreground = new SolidColorBrush(Color.FromRgb(166, 190, 211)), FontSize = 11, Margin = new Thickness(0, 8, 0, 4) });
        var password = new PasswordBox { Padding = new Thickness(9, 7, 9, 7), Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)), Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)), BorderBrush = new SolidColorBrush(Color.FromRgb(38, 74, 108)) };
        panel.Children.Add(password);
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(255, 130, 140)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) });
        var save = new Button { Content = "Salvar", IsDefault = true, Padding = new Thickness(12, 6, 12, 6), Background = new SolidColorBrush(Color.FromRgb(25, 112, 201)), Foreground = Brushes.White };
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        save.Click += (_, _) =>
        {
            if (!Uri.TryCreate(site.Text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                error.Text = "Digite um endereço iniciado por https:// ou http://.";
                return;
            }
            if (password.Password.Length == 0)
            {
                error.Text = "Digite a senha que deseja guardar.";
                return;
            }
            dialog.DialogResult = true;
        };
        if (dialog.ShowDialog() != true)
            return Task.FromResult(false);

        if (!Uri.TryCreate(site.Text.Trim(), UriKind.Absolute, out var uri))
            return Task.FromResult(false);
        var normalizedSite = uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath;
        _vaultPasswords = MergePasswords(_vaultPasswords, [new VaultCredential
        {
            Site = normalizedSite,
            Name = name.Text.Trim(),
            Username = username.Text.Trim(),
            Password = password.Password,
            UpdatedAt = DateTime.UtcNow
        }]);
        _vaultChangeVersion++;
        UpdatePasswordFillButton();
        return Task.FromResult(true);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton is null)
            return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "Restaurar" : "Maximizar";
    }

    private void Games_Click(object sender, RoutedEventArgs e) => NavigateAddress("https://www.crazygames.com/");

    private async void SaveSession_Click(object sender, RoutedEventArgs e)
    {
        _savePending = true;
        await SaveSessionAsync();
        StatusText.Text = "Sessão salva";
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var version = CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "não encontrado";
        MessageBox.Show(this, $"Neura Play\nMotor: Microsoft Edge WebView2 {version}\n\nCompatível com HTML5, WebGL e WebAssembly.", "Sobre o Neura Play", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateAddress(AddressBox.Text);
            e.Handled = true;
        }
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        AddressHint.Visibility = string.IsNullOrEmpty(AddressBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NavigateAddress(string text)
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;
        var target = ResolveAddress(text);
        tab.Url = target;
        if (tab.WebView is null)
            _ = EnsureTabLoadedAsync(tab);
        else
            tab.WebView.CoreWebView2.Navigate(target);
        RequestSave();
    }

    private string ResolveAddress(string text)
    {
        var value = text.Trim();
        if (value.Length == 0)
            return StartPageUrl;
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" or "file")
            return absolute.AbsoluteUri;
        if (value.Contains(' ') || (!value.Contains('.') && !value.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)))
            return SearchUrl(value);
        return "https://" + value;
    }

    private void SearchEngine_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = SearchEngineButton,
            Placement = PlacementMode.Bottom,
            Background = new SolidColorBrush(Color.FromRgb(12, 27, 45)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(29, 56, 85)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5)
        };

        foreach (var engine in new[] { "Google", "Bing", "DuckDuckGo" })
        {
            var item = new MenuItem
            {
                Header = engine,
                IsCheckable = true,
                IsChecked = engine == _searchEngine,
                Foreground = Brushes.White,
                Background = Brushes.Transparent,
                Padding = new Thickness(12, 8, 32, 8)
            };
            item.Click += (_, _) => SetSearchEngine(engine);
            menu.Items.Add(item);
        }

        SearchEngineButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void SetSearchEngine(string engine)
    {
        _searchEngine = NormalizeSearchEngine(engine);
        UpdateSearchEngineButton();
        foreach (var tab in _tabs.Where(tab => tab.IsStartPage && tab.WebView is not null))
            tab.WebView!.CoreWebView2.NavigateToString(CreateStartPageHtml());
        RequestSave();
    }

    private void UpdateSearchEngineButton() => SearchEngineLabel.Text = _searchEngine;

    private static string NormalizeSearchEngine(string? engine) => engine is "Bing" or "DuckDuckGo" ? engine : "Google";

    private string SearchUrl(string query)
    {
        var endpoint = _searchEngine switch
        {
            "Bing" => "https://www.bing.com/search?q=",
            "DuckDuckGo" => "https://duckduckgo.com/?q=",
            _ => "https://www.google.com/search?q="
        };
        return endpoint + Uri.EscapeDataString(query);
    }

    private string SearchEndpoint => _searchEngine switch
    {
        "Bing" => "https://www.bing.com/search",
        "DuckDuckGo" => "https://duckduckgo.com/",
        _ => "https://www.google.com/search"
    };

    private static string NormalizeSessionUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url is "about:ultra-start" or "about:neura-home" || url.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))
            return StartPageUrl;
        return url;
    }

    private static string NormalizeSavedAddress(string url)
    {
        if (url == StartPageUrl || string.IsNullOrWhiteSpace(url))
            return "about:blank";
        return url;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.L) { AddressBox.Focus(); AddressBox.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.T) { CreateTab(StartPageUrl, "Nova aba", select: true); e.Handled = true; }
            else if (e.Key == Key.H) { History_Click(this, new RoutedEventArgs()); e.Handled = true; }
            else if (e.Key == Key.D) { ToggleFavorite(); e.Handled = true; }
            else if (e.Key == Key.W && Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab) { CloseTab(tab); e.Handled = true; }
            else if (e.Key == Key.Tab && _tabs.Count > 1) { Tabs.SelectedIndex = (Tabs.SelectedIndex + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? _tabs.Count - 1 : 1)) % _tabs.Count; e.Handled = true; }
            else if (e.Key >= Key.D1 && e.Key <= Key.D8) { var index = (int)e.Key - (int)Key.D1; if (index < _tabs.Count) Tabs.SelectedIndex = index; e.Handled = true; }
            else if (e.Key == Key.D9 && _tabs.Count > 0) { Tabs.SelectedIndex = _tabs.Count - 1; e.Handled = true; }
        }
        else if (e.Key == Key.F5) { Reload_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.F6) { AddressBox.Focus(); AddressBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && e.Key == Key.Left) { Back_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && e.Key == Key.Right) { Forward_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && e.Key == Key.G) { SetGamerMode(!_gamerMode); e.Handled = true; }
    }

    private WindowStyle _normalWindowStyle;
    private WindowState _normalWindowState;
    private bool _fullScreen;

    private void ToggleFullscreen()
    {
        if (!_fullScreen)
        {
            _normalWindowStyle = WindowStyle;
            _normalWindowState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            _fullScreen = true;
        }
        else
        {
            WindowStyle = _normalWindowStyle;
            WindowState = _normalWindowState == WindowState.Minimized ? WindowState.Normal : _normalWindowState;
            _fullScreen = false;
        }
    }

    private WebView2? ActiveWebView => Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab ? tab.WebView : null;

    private void SetGamerMode(bool enabled)
    {
        _gamerMode = enabled;
        UpdateGamerButton();
        if (enabled)
        {
            ApplyGamerPriority();
            StatusText.Text = "Modo gamer: processos WebView2 em prioridade Acima do normal";
        }
        else
        {
            RestorePriorities();
            StatusText.Text = "Modo gamer desativado";
        }
        RefreshStartPages();
        RequestSave();
    }

    private void RefreshStartPages()
    {
        foreach (var tab in _tabs.Where(tab => tab.IsStartPage && tab.WebView is not null))
            tab.WebView!.CoreWebView2.NavigateToString(CreateStartPageHtml());
    }

    private void UpdateGamerButton()
    {
        GamerLabel.Text = _gamerMode ? "Modo gamer: ON" : "Modo gamer: OFF";
        GamerLabel.Foreground = _gamerMode ? new SolidColorBrush(Color.FromRgb(112, 210, 163)) : new SolidColorBrush(Color.FromRgb(184, 201, 218));
        GamerDescription.Text = _gamerMode
            ? "WebView2 acima do normal. Outros apps podem responder mais devagar."
            : "Eleva a prioridade do WebView2. Não libera RAM nem garante mais FPS.";
        GamerButton.ToolTip = "Define a prioridade dos processos WebView2 como Acima do normal no Windows. Isso não libera RAM nem garante mais FPS; com carga alta, pode reduzir a resposta de outros programas.";
    }

    private void ApplyGamerPriority()
    {
        if (!_gamerMode || _environment is null)
            return;
        try
        {
            foreach (var info in _environment.GetProcessInfos())
            {
                try
                {
                    using var process = Process.GetProcessById((int)info.ProcessId);
                    if (!_originalPriorities.ContainsKey(process.Id))
                        _originalPriorities[process.Id] = process.PriorityClass;
                    process.PriorityClass = ProcessPriorityClass.AboveNormal;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        catch (InvalidOperationException) { }
    }

    private void RestorePriorities()
    {
        foreach (var (processId, priority) in _originalPriorities)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                process.PriorityClass = priority;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        _originalPriorities.Clear();
    }

    private void RequestSave()
    {
        _savePending = true;
        if (!_sessionTimer.IsEnabled && _ready)
            _sessionTimer.Start();
    }

    private async Task SaveSessionAsync()
    {
        if (!_savePending)
            return;
        if (_tabs.Count == 0)
            return;

        await _saveLock.WaitAsync();
        try
        {
            var activeIndex = Math.Max(0, Tabs.SelectedIndex);
            var session = new SessionData
            {
                ActiveTabIndex = activeIndex,
                GamerMode = _gamerMode,
                AdBlockEnabled = _adBlockEnabled,
                PasswordAutosaveEnabled = _passwordAutosaveEnabled,
                SearchEngine = _searchEngine,
                Favorites = _favorites.ToList(),
                DeletedFavorites = _deletedFavorites.ToList(),
                History = _history.ToList(),
                Tabs = _tabs.Select(tab => new SavedTab
                {
                    Url = tab.IsStartPage ? "" : tab.Url,
                    Title = tab.Title
                }).ToList()
            };
            await SessionStore.SaveAsync(SessionPath, session);
            _savePending = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            StatusText.Text = $"Não foi possível salvar a sessão: {ex.Message}";
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closeAfterSave)
        {
            RestorePriorities();
            foreach (var tab in _tabs)
                DisposeTabWebView(tab);
            return;
        }

        e.Cancel = true;
        _sessionTimer.Stop();
        _savePending = true;
        await SaveSessionAsync();
        _closeAfterSave = true;
        RestorePriorities();
        foreach (var tab in _tabs)
            DisposeTabWebView(tab);
        Close();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(force: true);

    private void SetUpdateStatus(string text, Color color)
    {
        UpdateStatusLabel.Text = text;
        UpdateStatusLabel.ToolTip = text;
        UpdateStatusDot.Fill = new SolidColorBrush(color);
    }

    private async Task CheckForUpdatesAsync(bool force = false)
    {
        if (_isCheckingForUpdates || !force && !NeuraPlayUpdater.ShouldCheck(_dataDirectory))
            return;

        _isCheckingForUpdates = true;
        if (IsLoaded)
        {
            CheckUpdatesButton.IsEnabled = false;
            SetUpdateStatus("Verificando no GitHub…", Color.FromRgb(94, 191, 255));
        }

        try
        {
            var release = await NeuraPlayUpdater.CheckAsync();
            NeuraPlayUpdater.MarkChecked(_dataDirectory);
            if (!IsLoaded)
                return;
            if (release is null)
            {
                SetUpdateStatus($"Atualizado · v{NeuraPlayUpdater.CurrentVersion.ToString(3)}", Color.FromRgb(87, 214, 162));
                return;
            }

            SetUpdateStatus($"Versão {release.Version} disponível", Color.FromRgb(255, 190, 91));

            var answer = MessageBox.Show(this,
                $"A versão {release.Version} do Neura Play está disponível. Sua versão atual é {NeuraPlayUpdater.CurrentVersion}.\n\nDeseja baixar e instalar a atualização agora? O navegador será fechado e reaberto ao concluir.",
                "Atualização do Neura Play", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer != MessageBoxResult.Yes)
                return;

            var installDirectory = NeuraPlayUpdater.GetInstalledDirectory();
            if (installDirectory is null)
            {
                SetUpdateStatus("Instale pelo Setup oficial", Color.FromRgb(255, 190, 91));
                MessageBox.Show(this, "A atualização automática está disponível para instalações feitas pelo instalador. Reinstale pelo instalador oficial para habilitá-la.",
                    "Atualização indisponível", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SetUpdateStatus($"Baixando v{release.Version}…", Color.FromRgb(94, 191, 255));
            StatusText.Text = $"Baixando atualização {release.Version}…";
            var setupPath = await NeuraPlayUpdater.DownloadAsync(release, _dataDirectory);
            var start = new ProcessStartInfo(setupPath) { UseShellExecute = true };
            start.ArgumentList.Add("--update");
            start.ArgumentList.Add("--install-dir");
            start.ArgumentList.Add(installDirectory);
            start.ArgumentList.Add("--wait-pid");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--launch");
            Process.Start(start);
            Close();
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            if (IsLoaded)
            {
                NeuraPlayUpdater.MarkChecked(_dataDirectory);
                SetUpdateStatus("Limite temporário do GitHub", Color.FromRgb(255, 190, 91));
                UpdateStatusLabel.ToolTip = "O GitHub limitou consultas públicas deste endereço. Tente novamente mais tarde.";
            }
        }
        catch (HttpRequestException)
        {
            if (IsLoaded)
            {
                SetUpdateStatus("Falha ao conectar ao GitHub", Color.FromRgb(255, 190, 91));
                UpdateStatusLabel.ToolTip = "Confira a conexão e tente novamente.";
            }
        }
        catch (TaskCanceledException)
        {
            if (IsLoaded)
                SetUpdateStatus("Verificação demorou demais", Color.FromRgb(255, 190, 91));
        }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                SetUpdateStatus("Falha ao verificar atualização", Color.FromRgb(244, 115, 125));
                StatusText.Text = "Não foi possível verificar atualizações";
            }
            Debug.WriteLine($"Neura Play update check failed: {ex}");
        }
        finally
        {
            _isCheckingForUpdates = false;
            if (IsLoaded)
                CheckUpdatesButton.IsEnabled = true;
        }
    }

    private string CreateStartPageHtml()
    {
        return StartPageTemplate.Replace("{{searchEndpoint}}", SearchEndpoint, StringComparison.Ordinal)
            .Replace("{{searchEngine}}", _searchEngine.ToUpperInvariant(), StringComparison.Ordinal)
            .Replace("{{tabCount}}", _tabs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{gamerState}}", _gamerMode ? "ATIVO" : "DESATIVADO", StringComparison.Ordinal)
            .Replace("{{gamerDescription}}", _gamerMode ? "WebView2 em prioridade acima do normal." : "Eleva a prioridade do WebView2; FPS não garantido.", StringComparison.Ordinal);
    }

    private string CreateHistoryPageHtml()
    {
        var clearButton = "<button class=clear type=button onclick=\"chrome.webview.postMessage('clear-history')\">Apagar histórico</button>";
        var html = new System.Text.StringBuilder(CreateListPageStart("Histórico", "Páginas visitadas neste navegador", _history.Count, clearButton));
        if (_history.Count == 0)
            html.Append("<div class=empty>Seu histórico aparecerá aqui conforme você navega.</div>");
        else
            foreach (var entry in _history)
                html.Append(BuildListEntry(entry.Title, entry.Url, entry.VisitedAt));
        html.Append("</section></main></body></html>");
        return html.ToString();
    }

    private string CreateFavoritesPageHtml()
    {
        var html = new System.Text.StringBuilder(CreateListPageStart("Favoritos", "Suas páginas salvas", _favorites.Count));
        if (_favorites.Count == 0)
            html.Append("<div class=empty>Abra uma página e use a estrela ao lado do endereço para salvá-la.</div>");
        else
            foreach (var entry in _favorites.OrderByDescending(item => item.AddedAt))
                html.Append(BuildListEntry(entry.Title, entry.Url, entry.AddedAt));
        html.Append("</section></main></body></html>");
        return html.ToString();
    }

    private static string CreateListPageStart(string title, string subtitle, int count, string actionHtml = "")
    {
        return """
            <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>__TITLE__ — Neura Play</title><style>
            *{box-sizing:border-box}body{margin:0;background:radial-gradient(ellipse at 80% 0,#11294a 0,transparent 34%),#050b13;color:#edf4fc;font:14px "Segoe UI",Arial,sans-serif;min-height:100vh}main{width:min(1000px,calc(100% - 48px));margin:0 auto;padding:38px 0 50px}.eyebrow{color:#65c6ff;text-transform:uppercase;font-size:10px;font-weight:700;letter-spacing:.16em}.head{display:flex;justify-content:space-between;align-items:flex-end;border-bottom:1px solid #1a334d;padding-bottom:18px;margin-bottom:16px}h1{font-size:34px;margin:7px 0 5px;letter-spacing:-.03em}p{color:#8ea3b8;margin:0;font-size:12px}.headactions{display:flex;align-items:center;gap:10px}.count{color:#9eb5ca;border:1px solid #24425f;background:#0a1928;padding:7px 10px;border-radius:7px;font-size:10px;white-space:nowrap}.clear{color:#d5eaff;border:1px solid #315879;background:#0b1c2c;padding:8px 11px;border-radius:7px;font:600 11px "Segoe UI",Arial,sans-serif;cursor:pointer;transition:background .15s,border-color .15s,transform .15s}.clear:hover{background:#12304a;border-color:#55bfff;transform:translateY(-1px)}.clear:active{transform:translateY(0)}.entry{display:grid;grid-template-columns:34px minmax(0,1fr) auto;gap:12px;align-items:center;text-decoration:none;color:#e5eef7;background:linear-gradient(145deg,#0b1927,#081522);border:1px solid #203c57;border-radius:10px;padding:12px 14px;margin:9px 0;box-shadow:0 7px 20px #0003;transition:transform .16s,border-color .16s,background .16s,box-shadow .16s}.entry:hover{transform:translateY(-1px);border-color:#4384b5;background:#0c2033;box-shadow:0 10px 24px #0004}.linkicon{width:30px;height:30px;border-radius:8px;background:#0d2c4b;color:#65c6ff;display:grid;place-items:center;font-size:15px}.copy{min-width:0}.copy b{display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;font-size:12px}.copy small{display:block;color:#72879c;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;font-size:10px;margin-top:4px}.entry time{font-size:10px;color:#8196aa;white-space:nowrap}.empty{margin-top:18px;padding:24px;border:1px dashed #29435c;border-radius:9px;color:#8196aa;text-align:center}@media(max-width:560px){main{width:calc(100% - 28px);padding-top:24px}.head{align-items:flex-start;gap:12px}.headactions{gap:6px;flex-wrap:wrap;justify-content:flex-end}.count{padding:7px}.clear{font-size:10px;padding:7px 8px}h1{font-size:29px}}
            </style></head><body><main><div class="head"><div><div class="eyebrow">Neura Play</div><h1>__TITLE__</h1><p>__SUBTITLE__</p></div><div class="headactions">__ACTIONS__<div class="count">__COUNT__ itens</div></div></div><section>
            """.Replace("__TITLE__", WebUtility.HtmlEncode(title), StringComparison.Ordinal)
                .Replace("__SUBTITLE__", WebUtility.HtmlEncode(subtitle), StringComparison.Ordinal)
                .Replace("__COUNT__", count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__ACTIONS__", actionHtml, StringComparison.Ordinal);
    }

    private static string BuildListEntry(string title, string url, DateTime timestamp)
    {
        if (!IsWebAddress(url))
            return "";
        var safeTitle = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(title) ? url : title);
        var safeUrl = WebUtility.HtmlEncode(url);
        var time = WebUtility.HtmlEncode(timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
        return $"<a class=entry href=\"{safeUrl}\"><span class=linkicon>↗</span><span class=copy><b>{safeTitle}</b><small>{safeUrl}</small></span><time>{time}</time></a>";
    }

    private static readonly string StartPageTemplate = """
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Painel Neura Play</title><style>
        *{box-sizing:border-box}body{--blue:#3389ff;--cyan:#72d0ff;--mint:#70dfb2;margin:0;min-height:100vh;color:#edf4fc;font:14px "Segoe UI",Arial,sans-serif;background:radial-gradient(ellipse at 76% 2%,#17365c 0,transparent 36%),linear-gradient(145deg,#060d17,#07111d 60%,#060d17);overflow:auto;scrollbar-color:#294967 #091421}
        main{width:min(1160px,calc(100% - 60px));margin:0 auto;padding:34px 0 28px}.hero{display:grid;grid-template-columns:minmax(0,1.3fr) minmax(270px,.78fr);min-height:280px;border:1px solid #23415f;border-radius:16px;overflow:hidden;background:linear-gradient(125deg,#0a1928,#081523 58%);box-shadow:0 20px 48px #0005;animation:rise-in .36s cubic-bezier(.2,.75,.25,1) both}.welcome{padding:30px 32px}.eyebrow{color:#77ceff;font-size:10px;font-weight:750;letter-spacing:.17em;text-transform:uppercase}.title{margin:12px 0 17px;font-size:clamp(32px,4vw,45px);font-weight:760;letter-spacing:-.04em}.title span{color:#73ceff}.statusline{display:flex;align-items:center;gap:14px;margin:0 0 18px}.statusring{width:56px;height:56px;border:5px solid #142b42;border-radius:50%;background:radial-gradient(circle at 32% 28%,#183752,#0b1b2a 70%);box-shadow:inset 0 0 0 1px #274760;display:grid;place-items:center;color:#80dfb9;font-size:19px;font-weight:750}.statuscopy b{display:block;font-size:13px}.statuscopy small{display:block;color:#9aacc0;font-size:11px;margin-top:5px}.search{display:flex;gap:8px;padding:6px;background:#091927;border:1px solid #294a69;border-radius:11px;max-width:720px;box-shadow:inset 0 1px #ffffff08;transition:border-color .18s,box-shadow .18s}.search:focus-within{border-color:#4b9fe2;box-shadow:0 0 0 3px #398cff20,inset 0 1px #ffffff0a}.search input{flex:1;min-width:0;border:0;outline:0;background:transparent;color:#eef5fc;padding:11px 12px;font-size:13px}.search input::placeholder{color:#7c91a7}.search button{border:1px solid #398bf0;background:linear-gradient(135deg,#1768df,#328dff);color:white;border-radius:8px;padding:0 17px;font-size:11px;font-weight:750;cursor:pointer;box-shadow:0 5px 14px #1264d344;transition:filter .16s,transform .16s,box-shadow .16s}.search button:hover{filter:brightness(1.12);transform:translateY(-1px);box-shadow:0 8px 18px #1264d355}.search button:active{transform:translateY(0)}.searchnote{color:#8298af;font-size:9px;letter-spacing:.09em;margin:10px 0 0 4px}.searchnote b{color:#a9dcf7}.promo{padding:30px 27px;background:radial-gradient(ellipse at 82% 15%,#1c4b83,#102b49 63%,#0c2036);border-left:1px solid #23415f;display:flex;flex-direction:column;align-items:flex-start;justify-content:center}.promoicon{width:38px;height:38px;padding:5px;border:1px solid #3479ae;background:#0d3151;border-radius:11px;margin-bottom:13px;box-shadow:0 8px 20px #03101f80}.promo h2{font-size:22px;line-height:1.16;margin:0 0 9px;letter-spacing:-.02em}.promo p{color:#aec0d3;font-size:11px;line-height:1.65;margin:0 0 18px;max-width:300px}.primary{display:inline-block;text-decoration:none;color:#f3f9ff;background:linear-gradient(135deg,#1469cf,#197ce5);border:1px solid #3c94e6;border-radius:8px;padding:10px 14px;font-size:10px;font-weight:750;letter-spacing:.05em;box-shadow:0 6px 15px #02101f50;transition:transform .16s,filter .16s}.primary:hover{background:linear-gradient(135deg,#1c78e6,#2895ff);transform:translateY(-1px);filter:brightness(1.08)}
        .stats{display:grid;grid-template-columns:repeat(3,1fr);gap:13px;margin-top:14px}.stat{min-height:84px;background:linear-gradient(145deg,#0c1a29,#091522);border:1px solid #203c57;border-radius:12px;padding:15px 18px;box-shadow:0 9px 24px #0002;transition:transform .18s,border-color .18s,background .18s;animation:rise-in .4s cubic-bezier(.2,.75,.25,1) both}.stat:nth-child(2){animation-delay:35ms}.stat:nth-child(3){animation-delay:70ms}.stat:hover{transform:translateY(-2px);border-color:#35648a;background:linear-gradient(145deg,#0d2032,#091522)}.stat small{display:block;color:#91a5b9;font-size:10px;letter-spacing:.04em}.stat b{display:block;color:#ecf5fc;font-size:18px;margin-top:8px}.stat b em{font-style:normal;color:#71cfff}.stat span{display:block;color:#8196aa;font-size:9px;margin-top:3px}.quick{margin-top:23px;animation:rise-in .45s .08s cubic-bezier(.2,.75,.25,1) both}.quickhead{display:flex;justify-content:space-between;align-items:center;margin-bottom:11px}.quickhead h2{font-size:15px;margin:0;letter-spacing:-.01em}.quickhead span{font-size:10px;color:#8499ad}.games{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px}.game{display:flex;align-items:center;gap:12px;text-decoration:none;color:#e7f0f8;padding:14px;border:1px solid #203c57;background:linear-gradient(145deg,#0d1c2c,#091522);border-radius:11px;box-shadow:0 6px 18px #0002;transition:transform .18s,border-color .18s,background .18s,box-shadow .18s}.game:hover{transform:translateY(-2px);border-color:#4384b5;background:linear-gradient(145deg,#11253a,#0b1928);box-shadow:0 12px 25px #0004}.gameicon{width:36px;height:36px;flex:0 0 36px;display:grid;place-items:center;border-radius:10px;color:#07111c;font-weight:800;font-size:12px;background:linear-gradient(135deg,#8bdcff,#4a92f5);box-shadow:inset 0 1px #ffffff80}.game:nth-child(2) .gameicon{background:linear-gradient(135deg,#ffc77c,#f08084)}.game:nth-child(3) .gameicon{background:linear-gradient(135deg,#d2b4ff,#819eff)}.game:nth-child(4) .gameicon{background:linear-gradient(135deg,#f4e985,#83ddb4)}.gamecopy b{display:block;font-size:11px;font-weight:700}.gamecopy small{display:block;color:#91a5b9;font-size:9px;margin-top:3px}.foot{color:#70869b;font-size:9px;margin:22px 2px 0;letter-spacing:.035em}.foot strong{color:#7dbfe9;font-weight:600}@keyframes rise-in{from{opacity:0;transform:translateY(7px)}to{opacity:1;transform:translateY(0)}}
        @media(max-width:760px){main{width:calc(100% - 28px);padding-top:17px}.hero{grid-template-columns:1fr}.welcome{padding:23px}.promo{border-left:0;border-top:1px solid #23415f}.games{grid-template-columns:repeat(2,minmax(0,1fr))}.stats{gap:8px}.stat{padding:12px}.stat b{font-size:15px}}
        @media(max-width:480px){.stats{grid-template-columns:1fr}.stat{min-height:70px}.quickhead span{display:none}.search button{padding:0 10px}.foot{line-height:1.7}}
        @media(prefers-reduced-motion:reduce){*,*::before,*::after{animation-duration:.01ms!important;animation-iteration-count:1!important;scroll-behavior:auto!important;transition-duration:.01ms!important}}
        </style></head><body><main>
        <section class="hero"><div class="welcome"><div class="eyebrow">Painel de navegação</div><h1 class="title">Neura <span>Play</span></h1><div class="statusline"><div class="statusring">N</div><div class="statuscopy"><b>Pronto para navegar</b><small>Abas e jogos em um só lugar.</small></div></div>
        <form class="search" action="{{searchEndpoint}}" method="get"><input name="q" autofocus placeholder="Pesquisar na web ou digitar endereço" aria-label="Pesquisar"><button type="submit">Pesquisar&nbsp; ↗</button></form><div class="searchnote">BUSCAR COM <b>{{searchEngine}}</b> · ALTERE PELO MENU LATERAL</div></div>
        <aside class="promo"><svg class="promoicon" viewBox="0 0 256 256" aria-hidden="true"><defs><linearGradient id="neura" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#8ad7ff"/><stop offset=".55" stop-color="#348cf5"/><stop offset="1" stop-color="#2f62ec"/></linearGradient></defs><path d="M54 190V66h37l74 88V66h37v124h-36L91 102v88z" fill="url(#neura)"/></svg><div class="eyebrow">Neura gaming</div><h2>Jogue direto no navegador.</h2><p>Abra jogos web com suporte a HTML5, WebGL e WebAssembly pelo motor Edge WebView2.</p><a class="primary" href="https://www.crazygames.com" target="_blank">EXPLORAR JOGOS&nbsp; ↗</a></aside></section>
        <section class="stats"><div class="stat"><small>ABAS ABERTAS</small><b>{{tabCount}}</b><span>Sem limite artificial de abas</span></div><div class="stat"><small>MECANISMO DE BUSCA</small><b><em>{{searchEngine}}</em></b><span>Você escolhe no menu lateral</span></div><div class="stat"><small>MODO GAMER</small><b><em>{{gamerState}}</em></b><span>{{gamerDescription}}</span></div></section>
        <section class="quick"><div class="quickhead"><h2>Acesso rápido</h2><span>Destinos de jogos populares</span></div><div class="games"><a class="game" href="https://www.roblox.com" target="_blank"><span class="gameicon">R</span><span class="gamecopy"><b>Roblox</b><small>Experiências e jogos</small></span></a><a class="game" href="https://www.crazygames.com" target="_blank"><span class="gameicon">CG</span><span class="gamecopy"><b>CrazyGames</b><small>Jogos no navegador</small></span></a><a class="game" href="https://poki.com" target="_blank"><span class="gameicon">P</span><span class="gamecopy"><b>Poki</b><small>Jogue sem instalar</small></span></a><a class="game" href="https://itch.io/games" target="_blank"><span class="gameicon">i</span><span class="gamecopy"><b>itch.io</b><small>Jogos independentes</small></span></a></div></section>
        <div class="foot">SUA SESSÃO É SALVA NESTE COMPUTADOR <strong>·</strong> CTRL+T NOVA ABA <strong>·</strong> CTRL+L PESQUISA</div></main></body></html>
        """;
}
