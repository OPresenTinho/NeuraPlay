using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace ultra_browser;

public partial class MainWindow : Window
{
    private const string StartPageUrl = "about:neura-home";
    private const string HistoryPageUrl = "about:neura-history";
    private const string FavoritesPageUrl = "about:neura-favorites";
    private const string SettingsPageUrl = "about:neura-settings";
    private const string HelpPageUrl = "about:neura-help";
    private const string RuntimeUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private readonly List<BrowserTab> _tabs = [];
    private readonly SemaphoreSlim _localSaveLock = new(1, 1);
    private readonly SemaphoreSlim _localVaultSaveLock = new(1, 1);
    private readonly SemaphoreSlim _localAdBlockExtensionLock = new(1, 1);
    private readonly SemaphoreSlim _adBlockBridgeLock = new(1, 1);
    private readonly string _dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeuraPlay");
    private readonly string _previousDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeuraNavegador");
    private readonly string _legacyDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UltraBrowser");
    private readonly string _profilesPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeuraPlay", "profiles.json");
    private readonly string _activeProfilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeuraPlay", "active-profile.txt");
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _downloadUiTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly List<ClosedTabSnapshot> _closedTabs = [];
    private readonly List<DownloadEntry> _downloads = [];
    private readonly Dictionary<int, ProcessPriorityClass> _originalPriorities = [];
    private readonly Dictionary<string, AdBlockProfileState> _adBlockStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PrivateBrowserSession> _privateSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _localAdBlockAllowedSites = new(StringComparer.OrdinalIgnoreCase);
    private List<FavoriteEntry> _localFavorites = [];
    private List<BrowserProfile> _browserProfiles = [];
    private BrowserProfile _activeBrowserProfile = new();
    private List<HistoryEntry> _localHistory = [];
    private List<VaultCredential> _localVaultPasswords = [];
    private List<VaultTombstone> _localDeletedFavorites = [];
    private List<VaultTombstone> _localDeletedPasswords = [];
    private CoreWebView2Environment? _localEnvironment;
    private WebView2? _adBlockBridgeView;
    private string ProfileDataDirectory => BrowserProfileStore.GetDataDirectory(_dataDirectory, _activeBrowserProfile);
    private string SessionPath => Path.Combine(ProfileDataDirectory, "session.json");
    private string GetProfileDataDirectory(string profileId) => BrowserProfileStore.GetDataDirectory(_dataDirectory, profileId);
    private string GetProfileSessionPath(string profileId) => Path.Combine(GetProfileDataDirectory(profileId), "session.json");
    private string WebViewDataPath => Path.Combine(ProfileDataDirectory, "Profile");
    private string LocalVaultPath => Path.Combine(ProfileDataDirectory, "vault-local.npvault");
    private string MasterPasswordPath => Path.Combine(ProfileDataDirectory, "vault-master.dpapi");
    private bool _ready;
    private bool _initializing;
    private bool _localGamerMode;
    private bool _localAdBlockEnabled = true;
    private bool _localPasswordAutosaveEnabled = true;
    private string? _localMasterPassword;
    private ContextMenu? _passwordSuggestionMenu;
    private long _vaultChangeVersion;
    private bool _recovering;
    private bool _savePending;
    private bool _closeAfterSave;
    private bool _isCheckingForUpdates;
    private bool _sidebarCollapsed;
    private bool _isReorderingTabs;
    private string? _selectedFavoriteFolder;
    private Window? _downloadsWindow;
    private StackPanel? _downloadsRows;
    private MenuItem? _reopenClosedMenuItem;
    private bool _tabWidthsUpdatePending;
    private bool _dragVisualApplied;
    private string _localSearchEngine = "Google";
    private BrowserProfileRuntime? _profileRuntime;
    private string? _requestedProfileId;
    private bool _restoreSessionOnLoad = true;
    private string? _startupUrl;
    private bool _startupIsPrivate;
    private BrowserTab? _pendingTransferredTab;
    private MainWindow? _transferSource;
    private BrowserTab? _dragCandidate;
    private BrowserTab? _dragSelectedTab;
    private Point _dragStartScreen;
    private bool _dragDetachInProgress;
    private int _browserRecoveryAttempts;
    private DateTime _lastBrowserRecoveryUtc;

    private SemaphoreSlim _saveLock => _profileRuntime?.SaveLock ?? _localSaveLock;
    private SemaphoreSlim _vaultSaveLock => _profileRuntime?.VaultSaveLock ?? _localVaultSaveLock;
    private SemaphoreSlim _adBlockExtensionLock => _profileRuntime?.AdBlockExtensionLock ?? _localAdBlockExtensionLock;
    private HashSet<string> _adBlockAllowedSites => _profileRuntime?.AdBlockAllowedSites ?? _localAdBlockAllowedSites;
    private List<FavoriteEntry> _favorites { get => _profileRuntime?.Favorites ?? _localFavorites; set { if (_profileRuntime is null) _localFavorites = value; else _profileRuntime.Favorites = value; } }
    private List<HistoryEntry> _history { get => _profileRuntime?.History ?? _localHistory; set { if (_profileRuntime is null) _localHistory = value; else _profileRuntime.History = value; } }
    private List<VaultCredential> _vaultPasswords { get => _profileRuntime?.VaultPasswords ?? _localVaultPasswords; set { if (_profileRuntime is null) _localVaultPasswords = value; else _profileRuntime.VaultPasswords = value; } }
    private List<VaultTombstone> _deletedFavorites { get => _profileRuntime?.DeletedFavorites ?? _localDeletedFavorites; set { if (_profileRuntime is null) _localDeletedFavorites = value; else _profileRuntime.DeletedFavorites = value; } }
    private List<VaultTombstone> _deletedPasswords { get => _profileRuntime?.DeletedPasswords ?? _localDeletedPasswords; set { if (_profileRuntime is null) _localDeletedPasswords = value; else _profileRuntime.DeletedPasswords = value; } }
    private CoreWebView2Environment? _environment { get => _profileRuntime is null ? _localEnvironment : _profileRuntime.Environment; set { if (_profileRuntime is null) _localEnvironment = value; else _profileRuntime.Environment = value; } }
    private bool _gamerMode { get => _profileRuntime?.GamerMode ?? _localGamerMode; set { if (_profileRuntime is null) _localGamerMode = value; else _profileRuntime.GamerMode = value; } }
    private bool _adBlockEnabled { get => _profileRuntime?.AdBlockEnabled ?? _localAdBlockEnabled; set { if (_profileRuntime is null) _localAdBlockEnabled = value; else _profileRuntime.AdBlockEnabled = value; } }
    private bool _passwordAutosaveEnabled { get => _profileRuntime?.PasswordAutosaveEnabled ?? _localPasswordAutosaveEnabled; set { if (_profileRuntime is null) _localPasswordAutosaveEnabled = value; else _profileRuntime.PasswordAutosaveEnabled = value; } }
    private string? _masterPassword { get => _profileRuntime is null ? _localMasterPassword : _profileRuntime.MasterPassword; set { if (_profileRuntime is null) _localMasterPassword = value; else _profileRuntime.MasterPassword = value; } }
    private string _searchEngine { get => _profileRuntime?.SearchEngine ?? _localSearchEngine; set { if (_profileRuntime is null) _localSearchEngine = value; else _profileRuntime.SearchEngine = value; } }

    public MainWindow()
        : this(null, restoreSession: true, transferSource: null, transferredTab: null, initialUrl: DefaultBrowserRegistration.GetStartupUrl())
    {
    }

    private MainWindow(string? profileId, bool restoreSession, MainWindow? transferSource, BrowserTab? transferredTab, string? initialUrl = null, bool initialIsPrivate = false)
    {
        InitializeComponent();
        _requestedProfileId = profileId;
        _restoreSessionOnLoad = restoreSession;
        _transferSource = transferSource;
        _pendingTransferredTab = transferredTab;
        _startupUrl = initialUrl;
        _startupIsPrivate = initialIsPrivate;
        _sessionTimer.Tick += async (_, _) => await SaveSessionAsync();
        _downloadUiTimer.Tick += (_, _) => UpdateDownloadRows();
        var tabStripMenu = CreateNeuraMenu(Tabs);
        AddContextAction(tabStripMenu, "Nova aba", () => CreateTab(StartPageUrl, "Nova aba", select: true));
        _reopenClosedMenuItem = new MenuItem { Header = "Reabrir aba fechada    Ctrl+Shift+T", Foreground = Brushes.White, IsEnabled = false };
        _reopenClosedMenuItem.Click += (_, _) => ReopenClosedTab();
        tabStripMenu.Items.Add(_reopenClosedMenuItem);
        Tabs.ContextMenu = tabStripMenu;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(WindowMessageHook);
    }

    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmGetMinMaxInfo || lParam == IntPtr.Zero)
            return IntPtr.Zero;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
            return IntPtr.Zero;
        var monitorInfo = new NativeMonitorInfo { Size = (uint)Marshal.SizeOf<NativeMonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return IntPtr.Zero;

        var minMax = Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);
        var bounds = _fullScreen ? monitorInfo.Monitor : monitorInfo.Work;
        minMax.MaxPosition.X = bounds.Left - monitorInfo.Monitor.Left;
        minMax.MaxPosition.Y = bounds.Top - monitorInfo.Monitor.Top;
        minMax.MaxSize.X = bounds.Right - bounds.Left;
        minMax.MaxSize.Y = bounds.Bottom - bounds.Top;
        Marshal.StructureToPtr(minMax, lParam, fDeleteOld: false);
        handled = true;
        return IntPtr.Zero;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        try
        {
            Tabs.ApplyTemplate();
            if (GetTabHeaderScrollViewer() is { } tabScroller)
                tabScroller.ScrollChanged += TabHeaderScrollViewer_ScrollChanged;
            QueueUpdateTabWidths();
            Directory.CreateDirectory(_dataDirectory);
            try { File.Delete(Path.Combine(_dataDirectory, "google-session.shared.dpapi")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Não foi possível remover a cópia antiga de cookies Google: {ex.Message}");
            }
            CleanupStalePrivateProfiles();
            _browserProfiles = BrowserProfileStore.Load(_profilesPath);
            var activeProfileId = File.Exists(_activeProfilePath) ? File.ReadAllText(_activeProfilePath).Trim() : "default";
            _activeBrowserProfile = _browserProfiles.FirstOrDefault(profile => string.Equals(profile.Id, _requestedProfileId ?? activeProfileId, StringComparison.OrdinalIgnoreCase))
                ?? _browserProfiles[0];
            if (_requestedProfileId is null)
                File.WriteAllText(_activeProfilePath, _activeBrowserProfile.Id, Encoding.UTF8);
            RefreshProfileButton();
            var previousSessionPath = Path.Combine(_previousDataDirectory, "session.json");
            var legacySessionPath = Path.Combine(_legacyDataDirectory, "session.json");
            var sessionPath = File.Exists(SessionPath) ? SessionPath : _activeBrowserProfile.Id == "default"
                ? File.Exists(previousSessionPath) ? previousSessionPath : legacySessionPath
                : SessionPath;
            var session = await Task.Run(() => SessionStore.Load(sessionPath));
            _profileRuntime = BrowserProfileRuntimeStore.GetOrCreate(_activeBrowserProfile.Id, session);
            await _profileRuntime.VaultLoadLock.WaitAsync();
            try
            {
                if (!_profileRuntime.VaultLoaded)
                {
                    await LoadVaultStateAsync(_profileRuntime);
                    _profileRuntime.VaultLoaded = true;
                }
            }
            finally
            {
                _profileRuntime.VaultLoadLock.Release();
            }

            var restoredTabs = 0;
            var shouldRestoreTabs = _restoreSessionOnLoad && !HasOtherWindowForProfile(_activeBrowserProfile.Id);
            if (shouldRestoreTabs)
            {
                var activeProfileTabIndex = -1;
                foreach (var profile in _browserProfiles)
                {
                    var profileSession = profile.Id == _activeBrowserProfile.Id
                        ? session
                        : await Task.Run(() => SessionStore.Load(GetProfileSessionPath(profile.Id)));
                    if (profileSession.Tabs.Count == 0 || HasOtherWindowForProfile(profile.Id))
                        continue;

                    var runtime = profile.Id == _activeBrowserProfile.Id
                        ? _profileRuntime
                        : BrowserProfileRuntimeStore.GetOrCreate(profile.Id, profileSession);
                    if (profile.Id == _activeBrowserProfile.Id)
                        activeProfileTabIndex = _tabs.Count + Math.Clamp(profileSession.ActiveTabIndex, 0, profileSession.Tabs.Count - 1);
                    foreach (var savedTab in profileSession.Tabs)
                    {
                        CreateTab(NormalizeSessionUrl(savedTab.Url), savedTab.Title, select: false, profile: profile, runtime: runtime, keepActive: savedTab.KeepActive, faviconPng: savedTab.FaviconPng);
                        if (++restoredTabs % 16 == 0)
                            await Dispatcher.Yield(DispatcherPriority.Background);
                    }
                }

                if (_tabs.Count > 0)
                    Tabs.SelectedIndex = activeProfileTabIndex >= 0 ? activeProfileTabIndex : 0;
            }

            if (_tabs.Count == 0 && _pendingTransferredTab is null)
            {
                var startUrl = string.IsNullOrWhiteSpace(_startupUrl) ? StartPageUrl : NormalizeSavedAddress(_startupUrl);
                var startTitle = startUrl == StartPageUrl ? "Nova aba" : GetAddressTitle(startUrl);
                CreateTab(startUrl, startTitle, select: false, isPrivate: _startupIsPrivate, profile: _activeBrowserProfile, runtime: _profileRuntime);
            }
            else if (!string.IsNullOrWhiteSpace(_startupUrl) && _pendingTransferredTab is null)
                CreateTab(NormalizeSavedAddress(_startupUrl), GetAddressTitle(_startupUrl), select: true, profile: _activeBrowserProfile, runtime: _profileRuntime);

            if (_tabs.Count > 0 && Tabs.SelectedIndex < 0)
                Tabs.SelectedIndex = 0;
            _environment = await GetProfileEnvironmentAsync(_profileRuntime);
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
                SetActiveProfileContext(activeTab.Profile, activeTab.ProfileRuntime);
                await EnsureProfileVaultLoadedAsync(activeTab);
                ShowTab(activeTab);
                await EnsureTabLoadedAsync(activeTab);
                foreach (var keepActiveTab in _tabs.Where(candidate => candidate.KeepActive && !ReferenceEquals(candidate, activeTab)).ToList())
                {
                    await EnsureTabLoadedAsync(keepActiveTab);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
            }

            if (_pendingTransferredTab is { } transferredTab && _transferSource is { } sourceWindow)
            {
                _pendingTransferredTab = null;
                _transferSource = null;
                sourceWindow.TransferTabTo(this, transferredTab);
            }

            if (_tabs.Any(tab => tab.ProfileRuntime.GamerMode))
                ApplyGamerPriority();
            StatusText.Text = $"{_tabs.Count} aba(s) restaurada(s)";
            RequestSave();

            _ = CheckForUpdatesAsync();
        }
        catch (Exception ex)
        {
            _initializing = false;
            _ready = false;
            ShowRuntimeError(ex);
        }
    }

    private void RefreshProfileButton()
    {
        if (ProfileButton is null)
            return;
        ProfileButton.Content = $"◉  {_activeBrowserProfile.Name}";
        ProfileButton.ToolTip = $"Perfil atual: {_activeBrowserProfile.Name}. Cookies, histórico, favoritos e senhas ficam separados neste PC. Use o backup manual para levar favoritos e senhas a outro computador.";
    }

    private async Task<BrowserProfileRuntime> GetProfileRuntimeAsync(BrowserProfile profile)
    {
        if (_profileRuntime is { } current && current.ProfileId == profile.Id)
            return current;
        if (BrowserProfileRuntimeStore.TryGet(profile.Id, out var existing))
            return existing;
        var session = await Task.Run(() => SessionStore.Load(GetProfileSessionPath(profile.Id)));
        return BrowserProfileRuntimeStore.GetOrCreate(profile.Id, session);
    }

    private void SetActiveProfileContext(BrowserProfile profile, BrowserProfileRuntime runtime)
    {
        _activeBrowserProfile = profile;
        _profileRuntime = runtime;
        _environment = runtime.Environment;
        try { File.WriteAllText(_activeProfilePath, profile.Id, Encoding.UTF8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        RefreshProfileButton();
        UpdateSearchEngineButton();
        UpdateGamerButton();
        UpdateAdBlockButton();
        UpdatePasswordSaveButton();
        if (_selectedFavoriteFolder is not null && !runtime.FavoriteFolders.Contains(_selectedFavoriteFolder, StringComparer.OrdinalIgnoreCase))
            _selectedFavoriteFolder = null;
        UpdateFavoritesFolderButton();
        RefreshFavoritesBar();
        FavoritesBarContainer.Visibility = runtime.ShowFavoritesBar ? Visibility.Visible : Visibility.Collapsed;
        FavoriteButton.ContextMenu = CreateFavoritesToolbarContextMenu();
        FavoritesBarContainer.ContextMenu = CreateFavoritesBarBackgroundContextMenu(runtime);
    }

    private async Task EnsureProfileVaultLoadedAsync(BrowserTab tab)
    {
        var runtime = tab.ProfileRuntime;
        await runtime.VaultLoadLock.WaitAsync();
        try
        {
            if (!runtime.VaultLoaded)
            {
                await LoadVaultStateAsync(runtime);
                runtime.VaultLoaded = true;
            }
        }
        finally
        {
            runtime.VaultLoadLock.Release();
        }
    }

    private static ContextMenu CreateNeuraMenu(FrameworkElement target, PlacementMode placement = PlacementMode.Bottom)
    {
        var background = new SolidColorBrush(Color.FromRgb(10, 23, 38));
        var foreground = new SolidColorBrush(Color.FromRgb(228, 239, 250));
        var hover = new SolidColorBrush(Color.FromRgb(20, 51, 79));
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = placement,
            Background = background,
            Foreground = foreground,
            BorderBrush = new SolidColorBrush(Color.FromRgb(35, 73, 107)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5),
            HasDropShadow = true
        };
        menu.Resources[SystemColors.MenuBrushKey] = background;
        menu.Resources[SystemColors.MenuTextBrushKey] = foreground;
        menu.Resources[SystemColors.WindowBrushKey] = background;
        menu.Resources[SystemColors.WindowTextBrushKey] = foreground;
        menu.Resources[SystemColors.ControlBrushKey] = background;
        menu.Resources[SystemColors.ControlTextBrushKey] = foreground;
        menu.Resources[SystemColors.HighlightBrushKey] = hover;
        menu.Resources[SystemColors.HighlightTextBrushKey] = Brushes.White;

        var itemStyle = new Style(typeof(MenuItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, foreground));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 7, 10, 7)));

        var itemTemplate = new ControlTemplate(typeof(MenuItem));
        var itemBorder = new FrameworkElementFactory(typeof(Border));
        itemBorder.Name = "MenuItemBorder";
        itemBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        itemBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        itemBorder.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var itemGrid = new FrameworkElementFactory(typeof(StackPanel));
        itemGrid.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        itemGrid.SetValue(FrameworkElement.MinHeightProperty, 30d);
        var check = new FrameworkElementFactory(typeof(TextBlock));
        check.Name = "CheckedMark";
        check.SetValue(TextBlock.TextProperty, "✓");
        check.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(104, 202, 255)));
        check.SetValue(TextBlock.FontSizeProperty, 11d);
        check.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        check.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        check.SetValue(FrameworkElement.WidthProperty, 18d);
        check.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        itemGrid.AppendChild(check);
        var header = new FrameworkElementFactory(typeof(ContentPresenter));
        header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        header.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        header.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        itemGrid.AppendChild(header);
        var arrow = new FrameworkElementFactory(typeof(TextBlock));
        arrow.Name = "SubmenuArrow";
        arrow.SetValue(TextBlock.TextProperty, "›");
        arrow.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(125, 155, 181)));
        arrow.SetValue(TextBlock.FontSizeProperty, 16d);
        arrow.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        arrow.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(FrameworkElement.WidthProperty, 14d);
        arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
        arrow.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        itemGrid.AppendChild(arrow);
        itemBorder.AppendChild(itemGrid);

        var popup = new FrameworkElementFactory(typeof(Popup));
        popup.Name = "PART_Popup";
        popup.SetValue(Popup.AllowsTransparencyProperty, true);
        popup.SetValue(Popup.FocusableProperty, false);
        popup.SetValue(Popup.PlacementProperty, PlacementMode.Right);
        popup.SetBinding(Popup.PlacementTargetProperty, new System.Windows.Data.Binding
        {
            RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent
        });
        popup.SetBinding(Popup.IsOpenProperty, new System.Windows.Data.Binding(nameof(MenuItem.IsSubmenuOpen))
        {
            RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent
        });
        var submenuBorder = new FrameworkElementFactory(typeof(Border));
        submenuBorder.SetValue(Border.BackgroundProperty, background);
        submenuBorder.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(35, 73, 107)));
        submenuBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        submenuBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        submenuBorder.SetValue(Border.PaddingProperty, new Thickness(4));
        submenuBorder.SetValue(Border.EffectProperty, new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = .35, Color = Colors.Black });
        var submenuItems = new FrameworkElementFactory(typeof(ItemsPresenter));
        submenuItems.SetValue(ItemsPresenter.SnapsToDevicePixelsProperty, true);
        submenuBorder.AppendChild(submenuItems);
        popup.AppendChild(submenuBorder);
        var templateRoot = new FrameworkElementFactory(typeof(Grid));
        templateRoot.AppendChild(itemBorder);
        templateRoot.AppendChild(popup);
        itemTemplate.VisualTree = templateRoot;
        itemTemplate.Triggers.Add(new Trigger
        {
            Property = MenuItem.IsHighlightedProperty,
            Value = true,
            Setters = { new Setter(Border.BackgroundProperty, hover, "MenuItemBorder"), new Setter(Control.ForegroundProperty, Brushes.White) }
        });
        itemTemplate.Triggers.Add(new Trigger
        {
            Property = MenuItem.IsCheckedProperty,
            Value = true,
            Setters = { new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CheckedMark") }
        });
        itemTemplate.Triggers.Add(new Trigger
        {
            Property = MenuItem.HasItemsProperty,
            Value = true,
            Setters = { new Setter(UIElement.VisibilityProperty, Visibility.Visible, "SubmenuArrow") }
        });
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, itemTemplate));
        itemStyle.Triggers.Add(new Trigger
        {
            Property = UIElement.IsEnabledProperty,
            Value = false,
            Setters = { new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(112, 135, 156))) }
        });
        menu.ItemContainerStyle = itemStyle;
        menu.Resources[typeof(MenuItem)] = itemStyle;

        var separatorStyle = new Style(typeof(Separator));
        separatorStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 1d));
        separatorStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 4, 8, 4)));
        separatorStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(35, 56, 77))));
        separatorStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        menu.Resources[typeof(Separator)] = separatorStyle;

        var template = new ControlTemplate(typeof(ContextMenu));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetValue(Border.PaddingProperty, new Thickness(5));
        border.SetValue(Border.ClipToBoundsProperty, true);
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        border.AppendChild(scroll);
        template.VisualTree = border;
        menu.Template = template;
        return menu;
    }

    private static Brush GetProfileBrush(string profileId)
    {
        var palette = new[]
        {
            Color.FromRgb(38, 119, 186), Color.FromRgb(49, 122, 104), Color.FromRgb(117, 79, 164),
            Color.FromRgb(169, 103, 40), Color.FromRgb(153, 67, 105), Color.FromRgb(46, 123, 139)
        };
        uint hash = 2166136261;
        foreach (var character in profileId)
            hash = (hash ^ character) * 16777619;
        return new SolidColorBrush(palette[(int)(hash % (uint)palette.Length)]);
    }

    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateNeuraMenu(ProfileButton);

        foreach (var profile in _browserProfiles)
        {
            var item = new MenuItem
            {
                Header = profile.Name,
                IsCheckable = true,
                IsChecked = profile.Id == _activeBrowserProfile.Id,
                Foreground = Brushes.White,
                Background = Brushes.Transparent,
                Padding = new Thickness(12, 8, 32, 8)
            };
            item.Click += async (_, _) => await SwitchProfileAsync(profile);
            menu.Items.Add(item);
        }

        AddContextSeparator(menu);
        var create = new MenuItem { Header = "Criar perfil…", Foreground = Brushes.White, Padding = new Thickness(12, 8, 32, 8) };
        create.Click += async (_, _) => await CreateBrowserProfileAsync();
        menu.Items.Add(create);
        if (_activeBrowserProfile.Id != "default")
        {
            var remove = new MenuItem { Header = $"Remover “{_activeBrowserProfile.Name}” deste PC…", Foreground = new SolidColorBrush(Color.FromRgb(255, 153, 162)), Padding = new Thickness(12, 8, 32, 8) };
            remove.Click += async (_, _) => await RemoveCurrentBrowserProfileAsync();
            menu.Items.Add(remove);
        }
        var syncInfo = new MenuItem
        {
            Header = "Cada perfil mantém seus dados separados neste PC",
            IsEnabled = false,
            Foreground = new SolidColorBrush(Color.FromRgb(153, 174, 195)),
            Padding = new Thickness(12, 8, 32, 8)
        };
        menu.Items.Add(syncInfo);
        ProfileButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void WindowButton_Click(object sender, RoutedEventArgs e)
    {
        _browserProfiles = BrowserProfileStore.Load(_profilesPath);
        var menu = CreateNeuraMenu(WindowButton);
        var heading = new MenuItem { Header = "ABRIR PERFIL EM", IsEnabled = false, Foreground = new SolidColorBrush(Color.FromRgb(111, 149, 181)), FontSize = 10, FontWeight = FontWeights.Bold, Padding = new Thickness(10, 7, 18, 5) };
        menu.Items.Add(heading);
        foreach (var profile in _browserProfiles)
        {
            var item = new MenuItem { Header = $"◉  {profile.Name}", Foreground = Brushes.White, Padding = new Thickness(10, 7, 18, 7) };
            var openTab = new MenuItem { Header = "Abrir em guia marcada", Foreground = Brushes.White, Padding = new Thickness(10, 7, 18, 7) };
            openTab.Click += async (_, _) => await OpenProfileTabAsync(profile);
            var openWindow = new MenuItem { Header = "Abrir em janela separada", Foreground = Brushes.White, Padding = new Thickness(10, 7, 18, 7) };
            openWindow.Click += (_, _) => OpenNewWindow(profile);
            item.Items.Add(openTab);
            item.Items.Add(openWindow);
            menu.Items.Add(item);
        }
        AddContextSeparator(menu);
        var createTab = new MenuItem { Header = "Criar perfil e abrir em guia…", Foreground = new SolidColorBrush(Color.FromRgb(112, 206, 255)), Padding = new Thickness(10, 7, 18, 7) };
        createTab.Click += async (_, _) => await CreateBrowserProfileAsync(openInNewTab: true);
        var createWindow = new MenuItem { Header = "Criar perfil e abrir em janela…", Foreground = new SolidColorBrush(Color.FromRgb(112, 206, 255)), Padding = new Thickness(10, 7, 18, 7) };
        createWindow.Click += async (_, _) => await CreateBrowserProfileAsync(openInNewWindow: true);
        menu.Items.Add(createTab);
        menu.Items.Add(createWindow);
        WindowButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private async Task OpenProfileTabAsync(BrowserProfile profile)
    {
        var runtime = await GetProfileRuntimeAsync(profile);
        var tab = CreateTab(StartPageUrl, profile.Name, select: true, profile: profile, runtime: runtime);
        SetActiveProfileContext(profile, runtime);
        await EnsureProfileVaultLoadedAsync(tab);
        await EnsureTabLoadedAsync(tab);
        StatusText.Text = $"Guia do perfil “{profile.Name}” aberta";
    }

    private void OpenNewWindow(BrowserProfile profile)
    {
        var window = new MainWindow(profile.Id, restoreSession: false, transferSource: null, transferredTab: null)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Show();
    }

    private void OpenAddressInNewWindow(BrowserTab sourceTab, string address, bool privateWindow = false)
    {
        var window = new MainWindow(sourceTab.Profile.Id, restoreSession: false, transferSource: null, transferredTab: null, initialUrl: address, initialIsPrivate: privateWindow)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Show();
    }

    private void OpenAddressInNewTab(BrowserTab sourceTab, string address, bool privateTab = false)
    {
        var tab = CreateTab(address, GetAddressTitle(address), select: true, isPrivate: sourceTab.IsPrivate || privateTab, profile: sourceTab.Profile, runtime: sourceTab.ProfileRuntime);
        if (_ready)
            _ = EnsureTabLoadedAsync(tab);
    }

    private static string GetAddressTitle(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return uri.Host;
        return "Nova guia";
    }

    private async Task CreateBrowserProfileAsync(bool openInNewWindow = false, bool openInNewTab = false)
    {
        var name = PromptProfileName();
        if (name is null)
            return;
        name = BrowserProfileStore.NormalizeName(name);
        if (name.Length == 0)
        {
            MessageBox.Show(this, "Digite um nome para o perfil.", "Perfis", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_browserProfiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "Já existe um perfil com esse nome neste PC.", "Perfis", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var profile = new BrowserProfile { Id = Guid.NewGuid().ToString("N"), Name = name };
        _browserProfiles.Add(profile);
        BrowserProfileStore.Save(_profilesPath, _browserProfiles);
        if (openInNewWindow)
            OpenNewWindow(profile);
        else if (openInNewTab)
            await OpenProfileTabAsync(profile);
        else
            await SwitchProfileAsync(profile);
    }

    private string? PromptProfileName()
    {
        var dialog = new Window
        {
            Title = "Criar perfil do Neura Play",
            Icon = Icon,
            Owner = this,
            Width = 420,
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
            Text = "Cada perfil tem seus próprios cookies, histórico, favoritos e senhas neste PC. Para levar favoritos e senhas a outro computador, exporte o backup do cofre e restaure no perfil escolhido.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(171, 190, 208)),
            Margin = new Thickness(0, 0, 0, 13)
        });
        var nameBox = new TextBox
        {
            MaxLength = 32,
            Padding = new Thickness(10, 8, 10, 8),
            FontSize = 14,
            Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 74, 108))
        };
        panel.Children.Add(nameBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = MakeVaultButton("Cancelar");
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        var create = MakeVaultButton("Criar perfil", primary: true);
        create.IsDefault = true;
        create.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(create);
        panel.Children.Add(buttons);
        dialog.Content = WrapNeuraDialog(dialog, "Criar perfil", panel);
        nameBox.Focus();
        return dialog.ShowDialog() == true ? nameBox.Text : null;
    }

    private async Task RemoveCurrentBrowserProfileAsync()
    {
        var profile = _activeBrowserProfile;
        if (HasOtherWindowForProfile(profile.Id))
        {
            MessageBox.Show(this, $"Feche as outras janelas do perfil “{profile.Name}” antes de removê-lo.", "Perfil em uso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var result = MessageBox.Show(this,
            $"Remover o perfil “{profile.Name}” e os dados locais dele deste PC? O cofre na nuvem não será apagado.",
            "Remover perfil", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
            return;

        await SwitchProfileAsync(_browserProfiles.First(profileItem => profileItem.Id == "default"));
        var directory = BrowserProfileStore.GetDataDirectory(_dataDirectory, profile);
        if (Directory.Exists(directory))
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"O perfil saiu da lista, mas alguns arquivos ainda estão em uso: {ex.Message}", "Remover perfil", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        _browserProfiles.RemoveAll(profileItem => profileItem.Id == profile.Id);
        BrowserProfileStore.Save(_profilesPath, _browserProfiles);
    }

    private async Task SwitchProfileAsync(BrowserProfile profile)
    {
        if (_activeBrowserProfile.Id == profile.Id)
            return;

        _sessionTimer.Stop();
        _savePending = true;
        await SaveSessionAsync();
        if (HasOtherWindowForProfile(_activeBrowserProfile.Id))
        {
            _savePending = true;
            await SaveSessionAsync(excludeThisWindow: true);
        }
        _ready = false;
        _initializing = true;
        _passwordSuggestionMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        await EndPrivateSessionAsync(closeWindow: true);
        foreach (var tab in _tabs)
            DisposeTabWebView(tab);
        await DisposeAdBlockBridgeAsync();
        _tabs.Clear();
        Tabs.Items.Clear();
        BrowserSurface.Children.Clear();
        _profileRuntime = null;
        _localEnvironment = null;
        _adBlockStates.Clear();
        _adBlockAllowedSites.Clear();

        _activeBrowserProfile = profile;
        File.WriteAllText(_activeProfilePath, profile.Id, Encoding.UTF8);
        Directory.CreateDirectory(ProfileDataDirectory);
        _favorites = [];
        _history = [];
        _vaultPasswords = [];
        _deletedFavorites = [];
        _deletedPasswords = [];
        _masterPassword = null;
        _gamerMode = false;
        _adBlockEnabled = true;
        _passwordAutosaveEnabled = true;
        _searchEngine = "Google";

        var session = await Task.Run(() => SessionStore.Load(SessionPath));
        _profileRuntime = BrowserProfileRuntimeStore.GetOrCreate(profile.Id, session);
        await _profileRuntime.VaultLoadLock.WaitAsync();
        try
        {
            if (!_profileRuntime.VaultLoaded)
            {
                await LoadVaultStateAsync(_profileRuntime);
                _profileRuntime.VaultLoaded = true;
            }
        }
        finally
        {
            _profileRuntime.VaultLoadLock.Release();
        }

        if (!HasOtherWindowForProfile(profile.Id))
            foreach (var savedTab in session.Tabs)
                CreateTab(NormalizeSessionUrl(savedTab.Url), savedTab.Title, select: false, profile: profile, runtime: _profileRuntime, keepActive: savedTab.KeepActive, faviconPng: savedTab.FaviconPng);
        if (_tabs.Count == 0)
            CreateTab(StartPageUrl, "Nova aba", select: false, profile: profile, runtime: _profileRuntime);

        Tabs.SelectedIndex = Math.Clamp(session.ActiveTabIndex, 0, _tabs.Count - 1);
        RefreshProfileButton();
        UpdateSearchEngineButton();
        UpdateGamerButton();
        UpdateAdBlockButton();
        UpdatePasswordSaveButton();
        RefreshFavoritesBar();
        _environment = await GetProfileEnvironmentAsync(_profileRuntime);
        _ready = true;
        _initializing = false;
        _sessionTimer.Start();
        if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab activeTab)
        {
            SetActiveProfileContext(activeTab.Profile, activeTab.ProfileRuntime);
            await EnsureProfileVaultLoadedAsync(activeTab);
            ShowTab(activeTab);
            await EnsureTabLoadedAsync(activeTab);
            foreach (var keepActiveTab in _tabs.Where(candidate => candidate.KeepActive && !ReferenceEquals(candidate, activeTab)).ToList())
            {
                await EnsureTabLoadedAsync(keepActiveTab);
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        if (_gamerMode)
            ApplyGamerPriority();
        StatusText.Text = $"Perfil “{profile.Name}” · {_tabs.Count} aba(s)";
        RequestSave();
    }

    private BrowserTab CreateTab(string url, string title, bool select, bool isPrivate = false, BrowserProfile? profile = null, BrowserProfileRuntime? runtime = null, string? extensionId = null, bool keepActive = false, string? faviconPng = null)
    {
        profile ??= _activeBrowserProfile;
        runtime ??= _profileRuntime ?? BrowserProfileRuntimeStore.GetOrCreate(profile.Id, new SessionData());
        var titleBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? "Nova aba" : title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White
        };
        var surface = new Grid { Background = new SolidColorBrush(Color.FromRgb(16, 18, 22)) };
        var tab = new BrowserTab
        {
            Item = null!,
            Surface = surface,
            TitleBlock = titleBlock,
            OwnerWindow = this,
            Profile = profile,
            ProfileRuntime = runtime,
            Url = string.IsNullOrWhiteSpace(url) ? StartPageUrl : url,
            Title = string.IsNullOrWhiteSpace(title) ? "Nova aba" : title,
            IsPrivate = isPrivate,
            KeepActive = keepActive && !isPrivate,
            ExtensionId = extensionId
        };
        tab.PageIcon.SetPage(tab.Url);
        if (!isPrivate && IsWebAddress(tab.Url)) tab.PageIcon.Restore(faviconPng);
        tab.Item = CreateTabItem(tab);
        tab.Item.ToolTip = GetTabToolTip(tab);
        _tabs.Add(tab);
        Tabs.Items.Add(tab.Item);
        if (select || Tabs.SelectedIndex < 0)
            Tabs.SelectedItem = tab.Item;
        QueueUpdateTabWidths();
        return tab;
    }

    private static string GetTabToolTip(BrowserTab tab) =>
        $"{(tab.IsPrivate ? "Anônima" : tab.Profile.Name)} · {tab.Title}";

    private static TabItem CreateTabItem(BrowserTab tab)
    {
        var closeButton = new Button
        {
            Content = "×",
            Width = 20, Height = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0),
            FontSize = 15,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(157, 167, 180)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "Fechar aba",
            Focusable = false
        };
        var header = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(closeButton, Dock.Right);
        header.Children.Add(closeButton);
        header.Children.Add(tab.PageIcon);
        if (tab.IsPrivate)
            header.Children.Add(new TextBlock { Text = "◉", Foreground = new SolidColorBrush(Color.FromRgb(103, 198, 255)), FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Guia anônima" });
        else
        {
            var badge = new Border
            {
                Background = GetProfileBrush(tab.Profile.Id),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(4, 2, 4, 2),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tab.Profile.Name,
                Child = new TextBlock
                {
                    Text = tab.Profile.Name,
                    Foreground = Brushes.White,
                    FontSize = 9,
                    FontWeight = FontWeights.SemiBold,
                    MaxWidth = 72,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            tab.ProfileBadge = badge;
            DockPanel.SetDock(badge, Dock.Right);
            header.Children.Add(badge);
        }
        tab.AudioButton = new Button
        {
            Content = "\uE767",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 12,
            Padding = new Thickness(3, 1, 3, 1),
            Margin = new Thickness(3, 0, 0, 0),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(104, 198, 255)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            Visibility = Visibility.Collapsed
        };
        tab.AudioButton.Click += (_, _) => tab.OwnerWindow.ToggleTabMute(tab);
        tab.KeepActiveIndicator = new TextBlock
        {
            Text = "●",
            FontSize = 8,
            Foreground = new SolidColorBrush(Color.FromRgb(77, 205, 255)),
            Margin = new Thickness(5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = tab.KeepActive ? Visibility.Visible : Visibility.Collapsed,
            ToolTip = "Esta guia fica ativa em segundo plano"
        };
        DockPanel.SetDock(tab.KeepActiveIndicator, Dock.Right);
        DockPanel.SetDock(tab.AudioButton, Dock.Right);
        header.Children.Add(tab.KeepActiveIndicator);
        header.Children.Add(tab.AudioButton);
        header.Children.Add(tab.TitleBlock);

        var item = new TabItem { Header = header, Tag = tab, MinWidth = 82, MaxWidth = 240, Width = 240 };
        var tabMenu = CreateNeuraMenu(item, PlacementMode.MousePoint);
        var keepActiveMenuItem = new MenuItem
        {
            Header = "Manter guia sempre ativa",
            IsCheckable = true,
            IsChecked = tab.KeepActive,
            ToolTip = "Mantém esta página carregada em segundo plano; pode usar mais memória e bateria."
        };
        keepActiveMenuItem.Click += async (_, _) => await tab.OwnerWindow.SetTabKeepActiveAsync(tab, keepActiveMenuItem.IsChecked);
        tabMenu.Items.Add(keepActiveMenuItem);
        tabMenu.Items.Add(new Separator());
        AddContextAction(tabMenu, "Fechar guia", () => tab.OwnerWindow.CloseTab(tab));
        item.ContextMenu = tabMenu;
        closeButton.Click += (_, _) => tab.OwnerWindow.CloseTab(tab);
        return item;
    }

    private void QueueUpdateTabWidths()
    {
        if (_tabWidthsUpdatePending)
            return;
        _tabWidthsUpdatePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _tabWidthsUpdatePending = false;
            UpdateTabWidths();
        }));
    }

    private void Tabs_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        QueueUpdateTabWidths();
        UpdateTabScrollButtons();
    }

    private ScrollViewer? GetTabHeaderScrollViewer() =>
        Tabs.Template?.FindName("TabHeaderScrollViewer", Tabs) as ScrollViewer;

    private void TabHeaderScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e) => UpdateTabScrollButtons();

    private void UpdateTabWidths()
    {
        if (_tabs.Count == 0)
        {
            UpdateTabScrollButtons();
            return;
        }

        var available = Tabs.ActualWidth > 0 ? Tabs.ActualWidth - 8 : 240;
        var progressiveWidth = Math.Max(82, 240 - ((_tabs.Count - 1) * 14));
        var width = Math.Max(82, Math.Min(available / _tabs.Count - 5, progressiveWidth));
        foreach (var tab in _tabs)
        {
            tab.Item.Width = width;
            tab.Item.Padding = width < 130 ? new Thickness(5, 6, 5, 6) : new Thickness(9, 7, 9, 7);
            if (tab.ProfileBadge is not null)
            {
                bool compact = width < 180;
                tab.ProfileBadge.Width = compact ? 7 : double.NaN;
                tab.ProfileBadge.Height = compact ? 7 : double.NaN;
                tab.ProfileBadge.MaxWidth = 64;
                tab.ProfileBadge.Padding = compact ? new Thickness(0) : new Thickness(4, 2, 4, 2);
                tab.ProfileBadge.Child.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            }
            tab.Item.ToolTip = GetTabToolTip(tab);
        }
        UpdateTabScrollButtons();
    }

    private void TabsScrollLeft_Click(object sender, RoutedEventArgs e)
    {
        if (GetTabHeaderScrollViewer() is { } scroller)
            scroller.ScrollToHorizontalOffset(Math.Max(0, scroller.HorizontalOffset - 260));
    }

    private void TabsScrollRight_Click(object sender, RoutedEventArgs e)
    {
        if (GetTabHeaderScrollViewer() is { } scroller)
            scroller.ScrollToHorizontalOffset(Math.Min(scroller.ScrollableWidth, scroller.HorizontalOffset + 260));
    }

    private void UpdateTabScrollButtons()
    {
        if (TabsScrollLeftButton is null || TabsScrollRightButton is null || GetTabHeaderScrollViewer() is not { } scroller)
            return;
        TabsScrollLeftButton.IsEnabled = scroller.HorizontalOffset > 1;
        TabsScrollRightButton.IsEnabled = scroller.HorizontalOffset < scroller.ScrollableWidth - 1;
    }

    private void Tabs_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
        {
            _dragCandidate = null;
            return;
        }

        if (FindVisualAncestor<TabItem>(e.OriginalSource as DependencyObject)?.Tag is not BrowserTab tab)
        {
            _dragCandidate = null;
            return;
        }

        _dragCandidate = tab;
        _dragSelectedTab = tab;
        _dragVisualApplied = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
    }

    private void Tabs_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null || _dragDetachInProgress || e.LeftButton != MouseButtonState.Pressed)
            return;
        var draggedTab = _dragCandidate;

        var point = PointToScreen(e.GetPosition(this));
        if (Math.Abs(point.X - _dragStartScreen.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - _dragStartScreen.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var tabsOrigin = Tabs.PointToScreen(new Point(0, 0));
        var tabsBounds = new Rect(tabsOrigin, new Size(Tabs.ActualWidth, Tabs.ActualHeight));
        if (tabsBounds.Contains(point))
        {
            if (!_dragVisualApplied)
            {
                draggedTab.Item.Opacity = 0.88;
                _dragVisualApplied = true;
            }
            var position = e.GetPosition(Tabs);
            if (GetTabHeaderScrollViewer() is { } headerScroller)
            {
                if (position.X < 28 && headerScroller.HorizontalOffset > 0)
                    headerScroller.ScrollToHorizontalOffset(Math.Max(0, headerScroller.HorizontalOffset - 12));
                else if (position.X > Tabs.ActualWidth - 28 && headerScroller.HorizontalOffset < headerScroller.ScrollableWidth)
                    headerScroller.ScrollToHorizontalOffset(Math.Min(headerScroller.ScrollableWidth, headerScroller.HorizontalOffset + 12));
            }
            foreach (var candidate in _tabs.ToArray())
            {
                if (ReferenceEquals(candidate, draggedTab))
                    continue;
                if (Tabs.ItemContainerGenerator.ContainerFromItem(candidate.Item) is not TabItem container)
                    continue;
                var bounds = container.TransformToAncestor(Tabs).TransformBounds(new Rect(new Point(0, 0), container.RenderSize));
                if (!bounds.Contains(position))
                    continue;

                var fromIndex = _tabs.IndexOf(draggedTab);
                var targetIndex = _tabs.IndexOf(candidate) + (position.X >= bounds.Left + bounds.Width / 2 ? 1 : 0);
                if (targetIndex > fromIndex)
                    targetIndex--;
                targetIndex = Math.Clamp(targetIndex, 0, _tabs.Count - 1);
                if (fromIndex >= 0 && fromIndex != targetIndex)
                {
                    var moving = draggedTab;
                    var oldPositions = CaptureTabHeaderPositions();
                    _isReorderingTabs = true;
                    try
                    {
                        _tabs.RemoveAt(fromIndex);
                        _tabs.Insert(targetIndex, moving);
                        Tabs.Items.Remove(moving.Item);
                        Tabs.Items.Insert(targetIndex, moving.Item);
                        if (_dragSelectedTab is not null)
                            Tabs.SelectedItem = _dragSelectedTab.Item;
                    }
                    finally { _isReorderingTabs = false; }
                    AnimateTabHeaderPositions(oldPositions);
                    RequestSave();
                }
                return;
            }
            return;
        }
        var detachBounds = tabsBounds;
        detachBounds.Inflate(16, 16);
        if (detachBounds.Contains(point))
            return;

        var tab = draggedTab;
        tab.Item.Opacity = 1;
        _dragCandidate = null;
        _dragSelectedTab = null;
        _dragVisualApplied = false;
        _dragDetachInProgress = true;
        try
        {
            var window = new MainWindow(_activeBrowserProfile.Id, restoreSession: false, transferSource: this, transferredTab: tab)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = Left + Math.Max(35, (ActualWidth - Width) / 2 + 45),
                Top = Top + Math.Max(35, (ActualHeight - Height) / 2 + 45)
            };
            window.Show();
            window.Activate();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _dragDetachInProgress = false;
            StatusText.Text = $"Não foi possível criar outra janela: {ex.Message}";
        }
    }

    private void Tabs_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragCandidate is not null)
            _dragCandidate.Item.Opacity = 1;
        _dragCandidate = null;
        _dragSelectedTab = null;
        _dragVisualApplied = false;
        _dragDetachInProgress = false;
    }

    private Dictionary<BrowserTab, double> CaptureTabHeaderPositions()
    {
        var positions = new Dictionary<BrowserTab, double>();
        foreach (var tab in _tabs)
        {
            if (Tabs.ItemContainerGenerator.ContainerFromItem(tab.Item) is not TabItem container)
                continue;
            try { positions[tab] = container.TransformToAncestor(Tabs).Transform(new Point(0, 0)).X; }
            catch (InvalidOperationException) { }
        }
        return positions;
    }

    private void AnimateTabHeaderPositions(IReadOnlyDictionary<BrowserTab, double> oldPositions)
    {
        if (oldPositions.Count == 0)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            foreach (var tab in _tabs)
            {
                if (!oldPositions.TryGetValue(tab, out var oldX) || Tabs.ItemContainerGenerator.ContainerFromItem(tab.Item) is not TabItem container)
                    continue;
                double newX;
                try { newX = container.TransformToAncestor(Tabs).Transform(new Point(0, 0)).X; }
                catch (InvalidOperationException) { continue; }
                var offset = oldX - newX;
                if (Math.Abs(offset) < 1)
                    continue;

                var movement = new TranslateTransform(offset, 0);
                container.RenderTransform = movement;
                var slide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(105))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                slide.Completed += (_, _) =>
                {
                    movement.BeginAnimation(TranslateTransform.XProperty, null);
                    if (ReferenceEquals(container.RenderTransform, movement))
                        container.RenderTransform = Transform.Identity;
                };
                movement.BeginAnimation(TranslateTransform.XProperty, slide);
            }
        }));
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            try { current = VisualTreeHelper.GetParent(current); }
            catch (InvalidOperationException) { return null; }
        }
        return null;
    }

    private void TransferTabTo(MainWindow target, BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0 || !_ready)
            return;

        var wasSelected = ReferenceEquals(Tabs.SelectedItem, tab.Item);
        if (BrowserSurface.Children.Contains(tab.Surface))
            BrowserSurface.Children.Remove(tab.Surface);
        Tabs.Items.Remove(tab.Item);
        _tabs.RemoveAt(index);

        if (tab.IsPrivate)
        {
            if (_privateSessions.TryGetValue(tab.Profile.Id, out var privateSession))
                target._privateSessions[tab.Profile.Id] = privateSession;
        }

        tab.OwnerWindow = target;
        target._tabs.Add(tab);
        target.Tabs.Items.Add(tab.Item);
        target.Tabs.SelectedItem = tab.Item;

        if (_tabs.Count == 0)
            CreateTab(StartPageUrl, "Nova aba", select: true);
        else if (wasSelected && Tabs.SelectedIndex < 0)
            Tabs.SelectedIndex = Math.Clamp(index - 1, 0, _tabs.Count - 1);

        target.ShowTab(tab);
        QueueUpdateTabWidths();
        target.QueueUpdateTabWidths();
        target.UpdateAddressBar(tab);
        if (tab.WebView is null)
            _ = target.EnsureTabLoadedAsync(tab);
        else
            _ = target.ConfigureAdBlockingAsync(tab, tab.WebView.CoreWebView2, target.GetWebViewDataPath(tab));
        if (target._gamerMode)
            target.ApplyGamerPriority();
        RequestSave();
        target.RequestSave();

        if (tab.IsPrivate && !_tabs.Any(item => item.IsPrivate))
            _ = EndPrivateSessionAsync(tab);
    }

    private void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        if (!tab.IsPrivate && !tab.IsExtensionPage && (IsWebAddress(tab.Url) || tab.IsInternalPage))
        {
            _closedTabs.Insert(0, new ClosedTabSnapshot(tab.Url, tab.Title, tab.Profile, tab.ProfileRuntime, tab.KeepActive, tab.PageIcon.SavedPngFor(tab.Url)));
            if (_closedTabs.Count > 20)
                _closedTabs.RemoveAt(_closedTabs.Count - 1);
            if (_reopenClosedMenuItem is not null)
                _reopenClosedMenuItem.IsEnabled = true;
        }

        tab.IsClosed = true;
        DisposeTabWebView(tab);
        _tabs.RemoveAt(index);
        Tabs.Items.Remove(tab.Item);
        QueueUpdateTabWidths();
        if (_tabs.Count == 0)
        {
            CreateTab(StartPageUrl, "Nova aba", select: true);
        }
        else if (Tabs.SelectedIndex < 0)
        {
            Tabs.SelectedIndex = Math.Clamp(index - 1, 0, _tabs.Count - 1);
        }
        if (Tabs.SelectedItem is TabItem selectedItem && selectedItem.Tag is BrowserTab activeTab)
            ApplyTabMemoryTargets(activeTab);
        RequestSave();
        if (tab.IsPrivate && !_tabs.Any(item => item.IsPrivate))
            _ = EndPrivateSessionAsync(tab);
    }

    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isReorderingTabs || _initializing || Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;

        SetActiveProfileContext(tab.Profile, tab.ProfileRuntime);
        await EnsureProfileVaultLoadedAsync(tab);
        ShowTab(tab);
        UpdateAddressBar(tab);
        if (_ready)
            await EnsureTabLoadedAsync(tab, deferInitialNavigation: tab.IsPopupTargetPending);
        RequestSave();
    }

    private void ShowTab(BrowserTab tab)
    {
        BrowserSurface.Children.Clear();
        BrowserSurface.Children.Add(tab.Surface);
        ApplyTabMemoryTargets(tab);
        UpdateAddressBar(tab);
        var displayTitle = tab.IsHistoryPage ? "Histórico" : tab.IsFavoritesPage ? "Favoritos" : tab.IsSettingsPage ? "Configurações" : tab.IsHelpPage ? "Ajuda" : tab.IsStartPage ? "Painel Neura Play" : tab.Title;
        var modePrefix = tab.IsPrivate ? "Anônima · " : "";
        Title = tab.IsInternalPage ? $"{modePrefix}Neura Play" : $"{modePrefix}{displayTitle} — Neura Play";
        CaptionTitle.Text = modePrefix + displayTitle;
        UpdateFavoriteButton(tab);
        UpdatePasswordFillButton();
        UpdateSiteAdBlockButton();
    }

    private static void SetTabMemoryTarget(BrowserTab tab, CoreWebView2MemoryUsageTargetLevel target)
    {
        if (tab.WebView?.CoreWebView2 is not { } core)
            return;
        try
        {
            core.MemoryUsageTargetLevel = target;
        }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    private void ApplyTabMemoryTargets(BrowserTab activeTab)
    {
        foreach (var candidate in _tabs)
        {
            var keepNormalMemory = ReferenceEquals(candidate, activeTab) || candidate.KeepActive;
            SetTabMemoryTarget(candidate, keepNormalMemory
                ? CoreWebView2MemoryUsageTargetLevel.Normal
                : CoreWebView2MemoryUsageTargetLevel.Low);
        }
    }

    private async Task SetTabKeepActiveAsync(BrowserTab tab, bool keepActive)
    {
        if (tab.IsClosed)
            return;

        tab.KeepActive = keepActive;
        if (tab.KeepActiveIndicator is not null)
            tab.KeepActiveIndicator.Visibility = keepActive ? Visibility.Visible : Visibility.Collapsed;
        if (tab.Item.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault() is { } menuItem)
            menuItem.IsChecked = keepActive;

        var activeTab = (Tabs.SelectedItem as TabItem)?.Tag as BrowserTab ?? tab;
        ApplyTabMemoryTargets(activeTab);
        if (keepActive)
        {
            StatusText.Text = "Guia marcada para continuar ativa em segundo plano";
            await EnsureTabLoadedAsync(tab);
            ApplyTabMemoryTargets(activeTab);
        }
        else if (!ReferenceEquals(tab, activeTab))
            StatusText.Text = "A guia pode ser otimizada enquanto estiver em segundo plano";

        RequestSave();
    }

    private Task EnsureTabLoadedAsync(BrowserTab tab, bool deferInitialNavigation = false)
    {
        if (tab.LoadTask is { IsCompleted: false } inProgress)
            return inProgress;
        if (tab.WebView is not null)
            return Task.CompletedTask;
        tab.LoadTask = EnsureTabLoadedCoreAsync(tab, deferInitialNavigation);
        return tab.LoadTask;
    }

    private async Task EnsureTabLoadedCoreAsync(BrowserTab tab, bool deferInitialNavigation)
    {
        if (tab.WebView is not null || tab.IsLoading)
            return;

        tab.IsLoading = true;
        ShowTabPlaceholder(tab, "Preparando esta aba…", showRetry: false);
        var view = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        tab.WebView = view;
        tab.Surface.Children.Clear();
        tab.Surface.Children.Add(view);
        try
        {
            var useSharedGoogleProfile = ShouldUseSharedGoogleProfile(tab, tab.Url);
            tab.UsesSharedGoogleProfile = useSharedGoogleProfile;
            CoreWebView2Environment environment;
            if (tab.IsPrivate)
                environment = await EnsurePrivateEnvironmentAsync(tab);
            else if (useSharedGoogleProfile)
                environment = await GetProfileEnvironmentAsync(await GetProfileRuntimeAsync(new BrowserProfile()));
            else
                environment = await GetProfileEnvironmentAsync(tab.ProfileRuntime);
            if (tab.IsClosed)
            {
                if (tab.IsPrivate && !_tabs.Any(item => item.IsPrivate))
                    await EndPrivateSessionAsync(tab);
                return;
            }
            await view.EnsureCoreWebView2Async(environment);
            if (tab.IsClosed)
                return;
            view.CoreWebView2.Settings.IsZoomControlEnabled = true;
            view.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = true;
            view.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            view.CoreWebView2.Settings.IsBuiltInErrorPageEnabled = true;
            view.CoreWebView2.Settings.IsWebMessageEnabled = true;
            view.CoreWebView2.Settings.IsPasswordAutosaveEnabled = !tab.IsPrivate && tab.ProfileRuntime.PasswordAutosaveEnabled;
            view.CoreWebView2.Settings.IsGeneralAutofillEnabled = !tab.IsPrivate;
            if (useSharedGoogleProfile)
            {
                // Password storage belongs to a WebView2 profile. Keep the Google
                // environment from becoming a cross-profile password store.
                view.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
                view.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
            }
            var selectedTab = (Tabs.SelectedItem as TabItem)?.Tag as BrowserTab;
            SetTabMemoryTarget(tab, ReferenceEquals(selectedTab, tab) || tab.KeepActive
                ? CoreWebView2MemoryUsageTargetLevel.Normal
                : CoreWebView2MemoryUsageTargetLevel.Low);
            // WebView2 requires WebResourceRequested filters/handlers to be attached after
            // assigning a CoreWebView2 as NewWindow. The popup handler configures them afterward.
            if (!tab.IsPopupTargetPending && !tab.IsExtensionPage)
                await ConfigureAdBlockingAsync(tab, view.CoreWebView2, GetWebViewDataPath(tab));
            if (tab.IsClosed)
                return;
            view.CoreWebView2.DocumentTitleChanged += (_, _) => tab.OwnerWindow.UpdateTabTitle(tab, view.CoreWebView2.DocumentTitle);
            view.CoreWebView2.FaviconChanged += async (_, _) =>
            {
                await tab.PageIcon.RefreshAsync(tab, view);
                if (!tab.IsClosed && !tab.IsPrivate) tab.OwnerWindow.RequestSave();
            };
            view.CoreWebView2.IsDocumentPlayingAudioChanged += (_, _) => tab.OwnerWindow.UpdateTabAudio(tab);
            view.CoreWebView2.IsMutedChanged += (_, _) => tab.OwnerWindow.UpdateTabAudio(tab);
            view.CoreWebView2.DownloadStarting += (_, args) => tab.OwnerWindow.OnDownloadStarting(tab, args);
            view.CoreWebView2.SourceChanged += (_, args) => tab.OwnerWindow.OnSourceChanged(tab, view.CoreWebView2.Source, args.IsNewDocument);
            view.CoreWebView2.NavigationStarting += (_, args) => tab.OwnerWindow.OnNavigationStarting(tab, args);
            view.CoreWebView2.NavigationCompleted += (_, args) => tab.OwnerWindow.OnNavigationCompleted(tab, args);
            view.CoreWebView2.WebMessageReceived += (_, args) => tab.OwnerWindow.OnWebMessageReceived(tab, args);
            view.CoreWebView2.PermissionRequested += (_, args) => tab.OwnerWindow.OnPermissionRequested(tab, args);
            view.CoreWebView2.LaunchingExternalUriScheme += (_, args) => tab.OwnerWindow.OnLaunchingExternalUriScheme(tab, args);
            view.CoreWebView2.NewWindowRequested += (_, args) => tab.OwnerWindow.OnNewWindowRequested(tab, args);
            view.CoreWebView2.ContextMenuRequested += (_, args) => tab.OwnerWindow.OnWebViewContextMenuRequested(tab, args);
            view.CoreWebView2.WindowCloseRequested += (_, _) => tab.OwnerWindow.OnWindowCloseRequested(tab);
            view.CoreWebView2.ProcessFailed += (_, args) => tab.OwnerWindow.OnProcessFailed(tab, args);
            view.ZoomFactorChanged += (_, _) => tab.OwnerWindow.SaveSiteZoom(tab, view.ZoomFactor);

            if (deferInitialNavigation)
                return;

            if (tab.IsStartPage)
            {
                tab.LastInternalUrl = StartPageUrl;
                view.CoreWebView2.NavigateToString(tab.IsPrivate ? CreatePrivateStartPageHtml() : CreateStartPageHtml(tab.ProfileRuntime));
            }
            else if (tab.IsHistoryPage)
            {
                tab.LastInternalUrl = HistoryPageUrl;
                view.CoreWebView2.NavigateToString(CreateHistoryPageHtml(tab.ProfileRuntime));
            }
            else if (tab.IsFavoritesPage)
            {
                tab.LastInternalUrl = FavoritesPageUrl;
                view.CoreWebView2.NavigateToString(CreateFavoritesPageHtml(tab.ProfileRuntime));
            }
            else if (tab.IsSettingsPage)
            {
                tab.LastInternalUrl = SettingsPageUrl;
                view.CoreWebView2.NavigateToString(CreateSettingsPageHtml(tab));
            }
            else if (tab.IsHelpPage)
            {
                tab.LastInternalUrl = HelpPageUrl;
                view.CoreWebView2.NavigateToString(CreateHelpPageHtml());
            }
            else
                view.CoreWebView2.Navigate(NormalizeSavedAddress(tab.Url));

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
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var extensionUri) && extensionUri.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase))
        {
            if (tab.ExtensionId is null || !extensionUri.Host.Equals(tab.ExtensionId, StringComparison.OrdinalIgnoreCase))
            {
                args.Cancel = true;
                if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                    StatusText.Text = "Navegação para outra extensão foi bloqueada";
                return;
            }

            tab.Url = extensionUri.AbsoluteUri;
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                AddressBox.Text = extensionUri.AbsoluteUri;
            RequestSave();
        }
        else if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file")
        {
            var shouldUseSharedGoogleProfile = ShouldUseSharedGoogleProfile(tab, args.Uri);
            if (!tab.IsPrivate && tab.OpenerTab is null && shouldUseSharedGoogleProfile != tab.UsesSharedGoogleProfile)
            {
                args.Cancel = true;
                tab.Url = uri.AbsoluteUri;
                _ = Dispatcher.BeginInvoke(new Action(() => _ = RecreateTabForGoogleProfileAsync(tab, uri.AbsoluteUri)));
                return;
            }

            tab.ExtensionId = null;
            if (uri.Scheme == Uri.UriSchemeFile)
            {
                var currentSource = tab.WebView?.CoreWebView2.Source;
                var currentIsWeb = IsWebUri(currentSource) ||
                    (tab.OpenerTab is { IsClosed: false, WebView: not null } opener && IsWebUri(opener.WebView.CoreWebView2.Source));
                var explicitlyOpened = string.Equals(tab.PendingAddressBarFileNavigation, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
                if (explicitlyOpened)
                    tab.PendingAddressBarFileNavigation = null;
                if (currentIsWeb && !explicitlyOpened)
                {
                    args.Cancel = true;
                    if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                        StatusText.Text = "Arquivo local bloqueado: abra-o pela barra de endereço";
                    return;
                }
            }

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

    private void OnPermissionRequested(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs args)
    {
        args.SavesInProfile = false;
        var permission = args.PermissionKind switch
        {
            CoreWebView2PermissionKind.Camera => "usar a câmera",
            CoreWebView2PermissionKind.Microphone => "usar o microfone",
            CoreWebView2PermissionKind.Geolocation => "acessar sua localização",
            CoreWebView2PermissionKind.Notifications => "enviar notificações",
            CoreWebView2PermissionKind.ClipboardRead => "ler o conteúdo copiado",
            CoreWebView2PermissionKind.MultipleAutomaticDownloads => "baixar vários arquivos automaticamente",
            CoreWebView2PermissionKind.FileReadWrite => "ler ou gravar arquivos do computador",
            CoreWebView2PermissionKind.OtherSensors => "acessar sensores do dispositivo",
            CoreWebView2PermissionKind.MidiSystemExclusiveMessages => "acessar dispositivos MIDI",
            _ => null
        };

        // Leave lower-risk WebView2 features at their runtime defaults to avoid breaking games and web apps.
        if (permission is null)
            return;

        if (!args.IsUserInitiated || !Uri.TryCreate(args.Uri, UriKind.Absolute, out var origin) ||
            (origin.Scheme != Uri.UriSchemeHttps && !(origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback)))
        {
            args.State = CoreWebView2PermissionState.Deny;
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                StatusText.Text = $"Pedido para {permission} bloqueado: requer origem segura e uma ação sua";
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"{origin.IdnHost} pediu permissão para {permission}.\n\nA permissão vale apenas para esta solicitação e não será salva no perfil.",
            "Permissão do site",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        args.State = answer == MessageBoxResult.Yes ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
    }

    private static bool IsWebUri(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private void OnLaunchingExternalUriScheme(BrowserTab tab, CoreWebView2LaunchingExternalUriSchemeEventArgs args)
    {
        args.Cancel = true;
        if (!args.IsUserInitiated || !Uri.TryCreate(args.Uri, UriKind.Absolute, out var target))
        {
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                StatusText.Text = "Abertura de aplicativo externo bloqueada: não foi iniciada por você";
            return;
        }

        var origin = Uri.TryCreate(args.InitiatingOrigin, UriKind.Absolute, out var source)
            ? source.IdnHost
            : "esta página";
        var answer = MessageBox.Show(
            this,
            $"{origin} quer abrir outro aplicativo pelo protocolo {target.Scheme}:.\n\nSó permita se você esperava essa ação. O Neura não consegue verificar o aplicativo que será aberto.",
            "Abrir aplicativo externo?",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        args.Cancel = answer != MessageBoxResult.Yes;
    }

    private async void OnWebMessageReceived(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (tab.IsPrivate)
            return;
        if (tab.IsStartPage && string.Equals(args.WebMessageAsJson, "\"open-urban-vpn\"", StringComparison.Ordinal))
        {
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                await OpenUrbanVpnFromStartPageAsync(tab);
            return;
        }
        if (tab.IsSettingsPage)
        {
            await HandleSettingsPageMessageAsync(tab, args);
            return;
        }
        if (tab.IsHistoryPage && string.Equals(args.WebMessageAsJson, "\"clear-history\"", StringComparison.Ordinal))
        {
            ClearHistoryFromPage(tab);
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
        if (tab.IsPrivate || webView is null || GetHttpsOrigin(webView.CoreWebView2.Source) is null)
            return;
        try { await webView.CoreWebView2.ExecuteScriptAsync(PasswordFocusListenerScript); }
        catch (Exception) { /* The page may have navigated or closed while the listener was being installed. */ }
    }

    private void PasswordFill_Click(object sender, RoutedEventArgs e) => _ = OpenPasswordSuggestionsAsync();

    private async Task OpenPasswordSuggestionsAsync()
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;
        if (tab.IsPrivate)
        {
            StatusText.Text = "O Cofre de senhas fica indisponível em guias anônimas";
            return;
        }
        var origin = GetHttpsOrigin(tab.WebView?.CoreWebView2?.Source ?? tab.Url);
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
        if (tab?.IsPrivate == true)
        {
            PasswordFillButton.IsEnabled = false;
            PasswordFillButton.ToolTip = "Cofre de senhas indisponível em guia anônima";
            return;
        }
        var origin = GetHttpsOrigin(tab?.WebView?.CoreWebView2?.Source ?? tab?.Url);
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

    private bool HasVaultToUnlock() => _vaultPasswords.Count > 0 || File.Exists(LocalVaultPath);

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

    private void ClearHistoryFromPage(BrowserTab tab)
    {
        var history = tab.ProfileRuntime.History;
        if (history.Count == 0)
        {
            StatusText.Text = "O histórico já está vazio";
            return;
        }

        var result = MessageBox.Show(
            this,
            $"Apagar os {history.Count} itens do histórico? Esta ação não pode ser desfeita.",
            "Limpar histórico",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes)
            return;

        history.Clear();
        RequestSave();
        foreach (var historyTab in _tabs.Where(item => item.Profile.Id == tab.Profile.Id && item.IsHistoryPage && item.WebView is not null))
        {
            historyTab.LastInternalUrl = HistoryPageUrl;
            historyTab.WebView!.CoreWebView2.NavigateToString(CreateHistoryPageHtml(historyTab.ProfileRuntime));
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
        if (tab.IsClosed)
            return;
        try
        {
            if (!args.IsSuccess)
                StatusText.Text = $"Navegação interrompida: {args.WebErrorStatus}";
            else
            {
                tab.LastSuccessfulNavigationUtc = DateTime.UtcNow;
                if (tab.WebView is { } view) _ = tab.PageIcon.RefreshAsync(tab, view);
                ApplySiteZoom(tab);
                UpdateTabAudio(tab);
                if (!tab.IsExtensionPage)
                {
                    AddHistoryEntry(tab);
                    _ = InstallPasswordSuggestionListenerAsync(tab);
                }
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
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"Erro ao concluir a navegação: {ex}");
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
            {
                LoadProgress.IsIndeterminate = false;
                StatusText.Text = "A página carregou com um recurso incompleto";
            }
        }
    }

    private void OnSourceChanged(BrowserTab tab, string source, bool isNewDocument)
    {
        if (tab.IsClosed)
            return;
        try
        {
            if (Uri.TryCreate(source, UriKind.Absolute, out var extensionUri) &&
                extensionUri.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase) &&
                tab.ExtensionId is not null && extensionUri.Host.Equals(tab.ExtensionId, StringComparison.OrdinalIgnoreCase))
                tab.Url = extensionUri.AbsoluteUri;
            else if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file")
            {
                tab.ExtensionId = null;
                tab.Url = uri.AbsoluteUri;
            }
            else if (source.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) && tab.LastInternalUrl is not null)
                tab.Url = tab.LastInternalUrl;
            tab.PageIcon.SetPage(tab.Url, sameDocument: !isNewDocument);
            UpdateAddressBar(tab);
            UpdateFavoriteButton(tab);
            UpdatePasswordFillButton();
            UpdateSiteAdBlockButton();
            RequestSave();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"Erro ao atualizar o endereço da aba: {ex}");
        }
    }

    private async void OnNewWindowRequested(BrowserTab sourceTab, CoreWebView2NewWindowRequestedEventArgs args)
    {
        if (!args.IsUserInitiated)
        {
            args.Handled = true;
            if (ReferenceEquals(Tabs.SelectedItem, sourceTab.Item))
                StatusText.Text = Uri.TryCreate(args.Uri, UriKind.Absolute, out var blockedUri) && blockedUri.Scheme is "http" or "https"
                    ? $"Uma janela automática foi bloqueada: {blockedUri.Host}"
                    : "Uma janela automática do site foi bloqueada";
            return;
        }

        if (IsWebAddress(args.Uri) && !NeedsOpenerPreservingPopup(args.Uri, args.Name))
        {
            // Ordinary target=_blank links do not need window.opener. Navigating a host-created
            // tab avoids handing a second controller back into WebView2 for common links.
            args.Handled = true;
            try
            {
                OpenAddressInNewTab(sourceTab, args.Uri);
                StatusText.Text = "Link aberto em uma nova guia";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"Não foi possível abrir o link em uma nova guia: {ex}");
                StatusText.Text = "Não foi possível abrir o link em uma nova guia";
            }
            return;
        }

        // Take the deferral before handling the event so WebView2 keeps the popup request
        // alive while its profile-specific tab is initialized.
        CoreWebView2Deferral? deferral = null;
        BrowserTab? popupTab = null;
        var newWindowAssigned = false;
        try
        {
            deferral = args.GetDeferral();
            args.Handled = true;
            popupTab = CreateTab("about:blank", sourceTab.IsPrivate ? "Anônima" : "Nova guia", select: false, isPrivate: sourceTab.IsPrivate, profile: sourceTab.Profile, runtime: sourceTab.ProfileRuntime);
            popupTab.OpenerTab = sourceTab;
            popupTab.IsPopupTargetPending = true;
            Tabs.SelectedItem = popupTab.Item;
            ShowTab(popupTab);
            await EnsureTabLoadedAsync(popupTab, deferInitialNavigation: true);
            if (popupTab.WebView is null)
                throw new InvalidOperationException("Não foi possível preparar a janela do site.");

            // Assigning the unopened WebView preserves window.opener and postMessage for OAuth popups.
            args.NewWindow = popupTab.WebView.CoreWebView2;
            newWindowAssigned = true;
            await ConfigureAdBlockingAsync(popupTab, popupTab.WebView.CoreWebView2, GetWebViewDataPath(popupTab));
            popupTab.IsPopupTargetPending = false;
            RequestSave();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            args.Handled = true;
            Debug.WriteLine($"Não foi possível abrir o pop-up do site: {ex}");
            if (popupTab is not null && newWindowAssigned)
            {
                // Keep an already assigned WebView alive: WebView2 may still complete its
                // navigation even if a later optional setup step failed.
                popupTab.IsPopupTargetPending = false;
                Tabs.SelectedItem = popupTab.Item;
                ShowTab(popupTab);
                RequestSave();
                StatusText.Text = "A nova guia foi aberta; um recurso opcional não ficou disponível";
            }
            else if (popupTab is not null && IsWebAddress(args.Uri))
            {
                // If the popup WebView could not be handed to WebView2, use its target as
                // a regular tab instead of silently discarding a link such as a Discord invite.
                popupTab.IsPopupTargetPending = false;
                popupTab.OpenerTab = null;
                popupTab.Url = args.Uri;
                popupTab.Title = GetAddressTitle(args.Uri);
                popupTab.TitleBlock.Text = popupTab.Title;
                popupTab.Item.ToolTip = popupTab.Title;
                Tabs.SelectedItem = popupTab.Item;
                ShowTab(popupTab);
                if (popupTab.WebView is not null)
                    popupTab.WebView.CoreWebView2.Navigate(args.Uri);
                else
                    _ = EnsureTabLoadedAsync(popupTab);
                RequestSave();
                StatusText.Text = "O link abriu em uma guia de compatibilidade";
            }
            else
            {
                if (popupTab is not null)
                    CloseTab(popupTab);
                if (!sourceTab.IsClosed)
                    Tabs.SelectedItem = sourceTab.Item;
                StatusText.Text = "Não foi possível abrir a nova guia";
            }
        }
        finally
        {
            try { deferral?.Complete(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"O pedido de pop-up já havia sido encerrado: {ex.Message}");
            }
        }
    }

    private static bool NeedsOpenerPreservingPopup(string address, string? windowName)
    {
        if (!string.IsNullOrWhiteSpace(windowName) && !string.Equals(windowName.Trim(), "_blank", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return true;

        var host = uri.IdnHost;
        var path = uri.AbsolutePath;
        return host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("login.live.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("appleid.apple.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && path.Contains("/login/oauth", StringComparison.OrdinalIgnoreCase) ||
               path.Contains("/oauth", StringComparison.OrdinalIgnoreCase) ||
               path.Contains("/authorize", StringComparison.OrdinalIgnoreCase);
    }

    private void OnWebViewContextMenuRequested(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        if (tab.IsClosed || tab.WebView is null || args.ContextMenuTarget.IsEditable)
            return; // Preserve WebView2's native cut/copy/paste menu for editable fields.

        args.Handled = true;
        var target = args.ContextMenuTarget;
        var link = target.HasLinkUri && IsWebAddress(target.LinkUri) ? target.LinkUri! : null;
        var menu = CreateNeuraMenu(tab.WebView, PlacementMode.MousePoint);

        if (link is not null)
        {
            AddContextAction(menu, "Abrir hiperligação num novo separador", () => tab.OwnerWindow.OpenAddressInNewTab(tab, link));
            AddContextAction(menu, "Abrir hiperligação numa nova janela", () => tab.OwnerWindow.OpenAddressInNewWindow(tab, link, privateWindow: tab.IsPrivate));
            AddContextAction(menu, "Abrir hiperligação numa janela privada", () => tab.OwnerWindow.OpenAddressInNewWindow(tab, link, privateWindow: true));
            AddContextAction(menu, "Copiar endereço da hiperligação", () => tab.OwnerWindow.CopyContextText(link));
            AddContextAction(menu, "Adicionar hiperligação aos favoritos", () => tab.OwnerWindow.SaveFavorite(tab, link, GetAddressTitle(link)), enabled: !tab.IsPrivate);
            AddContextSeparator(menu);
        }

        AddContextAction(menu, "Voltar", () => tab.WebView?.CoreWebView2.GoBack(), enabled: tab.WebView.CoreWebView2.CanGoBack);
        AddContextAction(menu, "Avançar", () => tab.WebView?.CoreWebView2.GoForward(), enabled: tab.WebView.CoreWebView2.CanGoForward);
        AddContextAction(menu, "Recarregar", () => tab.WebView?.CoreWebView2.Reload());
        if (target.HasSelection && !string.IsNullOrWhiteSpace(target.SelectionText))
        {
            AddContextSeparator(menu);
            AddContextAction(menu, "Copiar seleção", () => tab.OwnerWindow.CopyContextText(target.SelectionText!));
        }
        AddContextAction(menu, "Selecionar tudo", () => _ = tab.WebView.CoreWebView2.ExecuteScriptAsync("document.execCommand('selectAll')"));
        if (!tab.IsPrivate && IsWebAddress(tab.Url))
            AddContextAction(menu, "Adicionar página aos favoritos", () => tab.OwnerWindow.SaveFavorite(tab, tab.Url, tab.Title));
        AddContextSeparator(menu);
        AddContextAction(menu, "Inspecionar elemento    Ctrl+Shift+C", () => tab.WebView?.CoreWebView2.OpenDevToolsWindow());
        menu.IsOpen = true;
    }

    private void CopyContextText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            StatusText.Text = "Copiado para a área de transferência";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            StatusText.Text = "Não foi possível copiar agora";
        }
    }

    private void OnWindowCloseRequested(BrowserTab tab)
    {
        var opener = tab.OpenerTab;
        if (opener is null)
            return;

        var owner = tab.OwnerWindow;
        try
        {
            owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!tab.IsClosed)
                    owner.CloseTab(tab);
                if (!opener.IsClosed)
                    opener.OwnerWindow.Tabs.SelectedItem = opener.Item;
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void OnProcessFailed(BrowserTab tab, CoreWebView2ProcessFailedEventArgs args)
    {
        App.WriteCrashLog("WebView2", new InvalidOperationException(
            $"ProcessFailedKind={args.ProcessFailedKind}; ExtensionPage={tab.IsExtensionPage}; ExtensionId={tab.ExtensionId ?? "none"}"));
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
            if (tab.IsExtensionPage)
            {
                QuarantineFailedExtensionTab(tab);
                try
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _ = RecreateTabAfterFailureAsync(tab)));
                }
                catch (InvalidOperationException) { }
                return;
            }

            if (tab.LastSuccessfulNavigationUtc != default && DateTime.UtcNow - tab.LastSuccessfulNavigationUtc > TimeSpan.FromSeconds(45))
                tab.RecoveryAttempts = 0;
            tab.RecoveryAttempts++;
            if (tab.RecoveryAttempts > 3)
            {
                ShowTabPlaceholder(tab, "Esta página falhou repetidamente. Recarregue para tentar de novo.", showRetry: true);
                return;
            }
            StatusText.Text = $"Aba interrompida; tentando recuperar ({tab.RecoveryAttempts})…";
            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (tab.IsClosed || tab.WebView is null)
                        return;
                    try { tab.WebView.CoreWebView2.Reload(); }
                    catch { _ = RecreateTabAfterFailureAsync(tab); }
                }));
            }
            catch (InvalidOperationException) { }
            return;
        }

        if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            if (_lastBrowserRecoveryUtc == default || DateTime.UtcNow - _lastBrowserRecoveryUtc > TimeSpan.FromSeconds(45))
                _browserRecoveryAttempts = 0;
            _lastBrowserRecoveryUtc = DateTime.UtcNow;
            _browserRecoveryAttempts++;
            if (_browserRecoveryAttempts > 3)
            {
                foreach (var affectedTab in _tabs)
                    ShowTabPlaceholder(affectedTab, "O motor falhou várias vezes em sequência. A recuperação automática foi interrompida para evitar um ciclo de recargas. Use Recarregar quando o navegador estabilizar.", showRetry: true);
                StatusText.Text = "Recuperação automática pausada após falhas repetidas do motor";
                return;
            }
            try { Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _ = RecreateAllTabsAfterBrowserFailureAsync())); }
            catch (InvalidOperationException) { }
        }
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
            foreach (var extensionTab in _tabs.Where(item => item.IsExtensionPage).ToArray())
                QuarantineFailedExtensionTab(extensionTab);

            foreach (var tab in _tabs)
                DisposeTabWebView(tab);

            foreach (var privateSession in _privateSessions.Values)
                privateSession.Environment = null;
            foreach (var state in _adBlockStates.Values)
            {
                state.Extension = null;
                state.Resolved = false;
                state.FallbackActive = false;
            }
            foreach (var tab in _tabs)
                tab.ProfileRuntime.Environment = null;
            _environment = await GetProfileEnvironmentAsync(_profileRuntime!);
            if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab activeTab)
                await EnsureTabLoadedAsync(activeTab);
            StatusText.Text = _tabs.Any(item => item.Title.EndsWith("· encerrada", StringComparison.Ordinal))
                ? "Motor recuperado; a guia da extensão que falhou foi fechada."
                : "Abas recuperadas após falha do motor";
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

    private void QuarantineFailedExtensionTab(BrowserTab tab)
    {
        if (!tab.IsExtensionPage)
            return;

        var extensionName = tab.Title;
        tab.ExtensionId = null;
        tab.Url = StartPageUrl;
        tab.Title = $"{extensionName} · encerrada";
        tab.TitleBlock.Text = tab.Title;
        tab.Item.ToolTip = $"{tab.Title}. A interface da extensão foi fechada após falha do motor.";
        tab.LastInternalUrl = StartPageUrl;
        tab.RecoveryAttempts = 0;
        if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
        {
            StatusText.Text = $"A interface de {extensionName} causou uma falha no motor; a aba foi isolada e o Neura Play está recuperando as demais.";
            Title = "Neura Play";
            CaptionTitle.Text = tab.Title;
            UpdateAddressBar(tab);
        }
        RequestSave();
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
            retry.Click += async (_, _) =>
            {
                tab.RecoveryAttempts = 0;
                _browserRecoveryAttempts = 0;
                _lastBrowserRecoveryUtc = default;
                await EnsureTabLoadedAsync(tab);
            };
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
        tab.Item.ToolTip = GetTabToolTip(tab);
        if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
        {
            var modePrefix = tab.IsPrivate ? "Anônima · " : "";
            Title = tab.IsInternalPage ? $"{modePrefix}Neura Play" : $"{modePrefix}{title} — Neura Play";
            CaptionTitle.Text = modePrefix + title;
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

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0)
        {
            StatusText.Text = "Não há abas fechadas para reabrir nesta sessão";
            return;
        }

        var closed = _closedTabs[0];
        _closedTabs.RemoveAt(0);
        if (_reopenClosedMenuItem is not null)
            _reopenClosedMenuItem.IsEnabled = _closedTabs.Count > 0;
        CreateTab(NormalizeSessionUrl(closed.Url), closed.Title, select: true, profile: closed.Profile, runtime: closed.Runtime, keepActive: closed.KeepActive, faviconPng: closed.FaviconPng);
        StatusText.Text = $"Aba reaberta: {closed.Title}";
    }

    private void ToggleTabMute(BrowserTab tab)
    {
        if (tab.WebView?.CoreWebView2 is not { } core)
            return;
        core.IsMuted = !core.IsMuted;
        UpdateTabAudio(tab);
    }

    private void UpdateTabAudio(BrowserTab tab)
    {
        if (tab.AudioButton is null)
            return;
        var isPlaying = tab.WebView?.CoreWebView2?.IsDocumentPlayingAudio == true;
        var isMuted = tab.WebView?.CoreWebView2?.IsMuted == true;
        tab.AudioButton.Visibility = isPlaying || isMuted ? Visibility.Visible : Visibility.Collapsed;
        tab.AudioButton.Content = isMuted ? "\uE74F" : "\uE767";
        tab.AudioButton.ToolTip = isMuted ? "Ativar som desta aba" : "Silenciar esta aba";
    }

    private static string? GetSiteKey(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.Host.ToLowerInvariant()
            : null;

    private void SaveSiteZoom(BrowserTab tab, double zoomFactor)
    {
        var site = GetSiteKey(tab.Url);
        if (site is null || !double.IsFinite(zoomFactor))
            return;
        var normalized = Math.Clamp(zoomFactor, 0.25, 5.0);
        if (tab.ProfileRuntime.SiteZoomFactors.TryGetValue(site, out var previous) && Math.Abs(previous - normalized) < 0.005)
            return;
        tab.ProfileRuntime.SiteZoomFactors[site] = normalized;
        RequestSave();
    }

    private void ApplySiteZoom(BrowserTab tab)
    {
        if (tab.WebView is null || GetSiteKey(tab.Url) is not { } site)
            return;
        var zoom = tab.ProfileRuntime.SiteZoomFactors.TryGetValue(site, out var factor) ? factor : 1.0;
        if (Math.Abs(tab.WebView.ZoomFactor - zoom) >= 0.005)
            tab.WebView.ZoomFactor = zoom;
    }

    private void NewPrivateTab_Click(object sender, RoutedEventArgs e)
    {
        CreateTab(StartPageUrl, "Anônima", select: true, isPrivate: true);
        StatusText.Text = "Guia anônima: dados temporários serão apagados ao fechar todas as guias anônimas";
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab)
        {
            tab.Url = StartPageUrl;
            tab.LastInternalUrl = StartPageUrl;
            tab.Title = "Painel Neura Play";
            tab.TitleBlock.Text = tab.Title;
            tab.Item.ToolTip = tab.Title;
            Title = tab.IsPrivate ? "Anônima · Neura Play" : "Neura Play";
            CaptionTitle.Text = (tab.IsPrivate ? "Anônima · " : "") + tab.Title;
            if (tab.WebView is null)
                _ = EnsureTabLoadedAsync(tab);
            else
                tab.WebView.CoreWebView2.NavigateToString(tab.IsPrivate ? CreatePrivateStartPageHtml() : CreateStartPageHtml(tab.ProfileRuntime));
            UpdateAddressBar(tab);
            UpdateFavoriteButton(tab);
            RequestSave();
        }
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        if ((Tabs.SelectedItem as TabItem)?.Tag is BrowserTab { IsPrivate: true })
        {
            StatusText.Text = "O histórico fica indisponível em guias anônimas";
            return;
        }
        if ((Tabs.SelectedItem as TabItem)?.Tag is BrowserTab historyTab)
            OpenInternalPage(HistoryPageUrl, "Histórico", CreateHistoryPageHtml(historyTab.ProfileRuntime));
    }

    private void Favorites_Click(object sender, RoutedEventArgs e)
    {
        if ((Tabs.SelectedItem as TabItem)?.Tag is not BrowserTab tab)
            return;
        if (tab.IsPrivate)
        {
            StatusText.Text = "Os favoritos ficam indisponíveis em guias anônimas";
            return;
        }
        OpenInternalPage(FavoritesPageUrl, "Favoritos", CreateFavoritesPageHtml(tab.ProfileRuntime));
    }

    private async void OpenInternalPage(string pageUrl, string title, string html)
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;
        tab.Url = pageUrl;
        tab.LastInternalUrl = pageUrl;
        tab.Title = title;
        tab.TitleBlock.Text = title;
        tab.Item.ToolTip = title;
        Title = tab.IsPrivate ? $"Anônima · {title} — Neura Play" : "Neura Play";
        CaptionTitle.Text = (tab.IsPrivate ? "Anônima · " : "") + title;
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
        if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab)
            tab.RecoveryAttempts = 0;
        _browserRecoveryAttempts = 0;
        _lastBrowserRecoveryUtc = default;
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
        if (tab.IsPrivate)
        {
            StatusText.Text = "Favoritos não podem ser alterados em uma guia anônima";
            return;
        }

        var favorites = tab.ProfileRuntime.Favorites;
        var favorite = favorites.FirstOrDefault(item => string.Equals(item.Url, tab.Url, StringComparison.OrdinalIgnoreCase));
        if (favorite is not null)
        {
            favorites.Remove(favorite);
            tab.ProfileRuntime.DeletedFavorites = MergeTombstones(tab.ProfileRuntime.DeletedFavorites, [new VaultTombstone { Key = FavoriteKey(favorite.Url), RemovedAt = DateTime.UtcNow }]);
            StatusText.Text = "Página removida dos favoritos";
        }
        else
        {
            tab.ProfileRuntime.DeletedFavorites = tab.ProfileRuntime.DeletedFavorites.Where(item => !string.Equals(item.Key, FavoriteKey(tab.Url), StringComparison.OrdinalIgnoreCase)).ToList();
            favorites.Add(new FavoriteEntry { Url = tab.Url, Title = string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title, AddedAt = DateTime.UtcNow });
            StatusText.Text = "Página salva nos favoritos";
        }

        RefreshFavoritesBar();
        UpdateFavoriteButton(tab);
        RefreshFavoritesPages(tab.ProfileRuntime);
        _vaultChangeVersion++;
        RequestSave();
        QueueVaultSave();
    }

    private void UpdateFavoriteButton(BrowserTab tab)
    {
        if (!ReferenceEquals(Tabs.SelectedItem, tab.Item))
            return;
        if (tab.IsPrivate)
        {
            FavoriteButton.Content = "☆";
            FavoriteButton.IsEnabled = false;
            FavoriteButton.ToolTip = "Favoritos ficam indisponíveis em guias anônimas";
            return;
        }
        FavoriteButton.IsEnabled = true;
        var isFavorite = IsWebAddress(tab.Url) && _favorites.Any(item => string.Equals(item.Url, tab.Url, StringComparison.OrdinalIgnoreCase));
        FavoriteButton.Content = isFavorite ? "★" : "☆";
        FavoriteButton.Foreground = isFavorite ? new SolidColorBrush(Color.FromRgb(103, 198, 255)) : new SolidColorBrush(Color.FromRgb(139, 166, 192));
        FavoriteButton.ToolTip = isFavorite ? "Remover dos favoritos (Ctrl+D)" : "Salvar página nos favoritos (Ctrl+D)";
    }

    private void RefreshFavoritesBar()
    {
        FavoritesBar.Children.Clear();
        var visibleFavorites = _selectedFavoriteFolder is null
            ? _favorites
            : _favorites.Where(favorite => string.Equals(favorite.Folder, _selectedFavoriteFolder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (visibleFavorites.Count == 0)
        {
            var message = _selectedFavoriteFolder is null ? "☆  Salve páginas nos favoritos com Ctrl+D" : $"Esta pasta ainda não tem favoritos: {_selectedFavoriteFolder}";
            FavoritesBar.Children.Add(new TextBlock { Text = message, Foreground = new SolidColorBrush(Color.FromRgb(100, 123, 145)), FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) });
            FavoritesScrollViewer.ScrollToHorizontalOffset(0);
            UpdateFavoritesScrollButtons();
            return;
        }

        foreach (var favorite in visibleFavorites)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = "★", Foreground = new SolidColorBrush(Color.FromRgb(85, 177, 235)), FontSize = 12, Margin = new Thickness(0, 0, 6, 0) });
            content.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(favorite.Title) ? favorite.Url : favorite.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 145, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(192, 208, 224)) });
            var button = new Button { Content = content, Style = (Style)FindResource("ChromeButton"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(2, 2, 2, 2), ToolTip = favorite.Url, Tag = favorite.Url };
            button.Click += (_, _) => NavigateAddress(favorite.Url);
            button.ContextMenu = CreateFavoriteContextMenu(button, favorite);
            FavoritesBar.Children.Add(button);
        }
        UpdateFavoritesFolderButton();
        UpdateFavoritesScrollButtons();
    }

    private void FavoritesScrollLeft_Click(object sender, RoutedEventArgs e) => FavoritesScrollViewer.ScrollToHorizontalOffset(Math.Max(0, FavoritesScrollViewer.HorizontalOffset - 240));

    private void FavoritesScrollRight_Click(object sender, RoutedEventArgs e) => FavoritesScrollViewer.ScrollToHorizontalOffset(Math.Min(FavoritesScrollViewer.ScrollableWidth, FavoritesScrollViewer.HorizontalOffset + 240));

    private void FavoritesScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateFavoritesScrollButtons();

    private void FavoritesScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFavoritesScrollButtons();

    private void UpdateFavoritesScrollButtons()
    {
        if (FavoritesScrollLeftButton is null || FavoritesScrollRightButton is null || FavoritesScrollViewer is null)
            return;
        FavoritesScrollLeftButton.IsEnabled = FavoritesScrollViewer.HorizontalOffset > 1;
        FavoritesScrollRightButton.IsEnabled = FavoritesScrollViewer.HorizontalOffset < FavoritesScrollViewer.ScrollableWidth - 1;
    }

    private void UpdateFavoritesFolderButton()
    {
        if (FavoritesFolderButton is not null)
            FavoritesFolderButton.Content = _selectedFavoriteFolder is null ? "Pastas ▾" : $"{_selectedFavoriteFolder} ▾";
    }

    private void FavoritesFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var runtime = _profileRuntime;
        if (runtime is null)
            return;
        var menu = CreateNeuraMenu(FavoritesFolderButton);
        AddContextAction(menu, _selectedFavoriteFolder is null ? "✓  Todos os favoritos" : "Todos os favoritos", () => SelectFavoriteFolder(null));
        foreach (var folder in runtime.FavoriteFolders.Order(StringComparer.CurrentCultureIgnoreCase))
        {
            var capturedFolder = folder;
            AddContextAction(menu, string.Equals(_selectedFavoriteFolder, folder, StringComparison.OrdinalIgnoreCase) ? $"✓  {folder}" : folder, () => SelectFavoriteFolder(capturedFolder));
        }
        AddContextSeparator(menu);
        AddContextAction(menu, "+ Criar pasta…", () => CreateFavoriteFolder(runtime));
        menu.PlacementTarget = FavoritesFolderButton;
        menu.IsOpen = true;
    }

    private void SelectFavoriteFolder(string? folder)
    {
        _selectedFavoriteFolder = folder;
        UpdateFavoritesFolderButton();
        RefreshFavoritesBar();
    }

    private void CreateFavoriteFolder(BrowserProfileRuntime runtime, FavoriteEntry? moveFavorite = null)
    {
        var dialog = new Window
        {
            Title = "Nova pasta de favoritos",
            Owner = this,
            Width = 390,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(6, 13, 23)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Nome da pasta", Foreground = new SolidColorBrush(Color.FromRgb(166, 190, 211)), Margin = new Thickness(0, 0, 0, 7) });
        var nameBox = new TextBox { Padding = new Thickness(9, 7, 9, 7), Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(38, 74, 108)) };
        panel.Children.Add(nameBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = MakeDownloadsButton("Cancelar");
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        cancel.Click += (_, _) => dialog.DialogResult = false;
        var create = MakeDownloadsButton("Criar pasta");
        create.IsDefault = true;
        create.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        nameBox.Focus();
        if (dialog.ShowDialog() != true)
            return;
        var name = nameBox.Text.Trim();
        if (name.Length == 0)
            return;
        if (!runtime.FavoriteFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
            runtime.FavoriteFolders.Add(name);
        if (moveFavorite is not null)
            moveFavorite.Folder = name;
        _selectedFavoriteFolder = name;
        UpdateFavoritesFolderButton();
        RefreshFavoritesBar();
        RequestSave();
        StatusText.Text = $"Pasta de favoritos criada: {name}";
    }

    private ContextMenu CreateFavoritesToolbarContextMenu()
    {
        var menu = CreateNeuraMenu(FavoriteButton);
        AddContextAction(menu, "Abrir favoritos", () =>
        {
            if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab)
                OpenFavoritesManager(tab);
        });
        AddContextAction(menu, "Mostrar/ocultar barra de favoritos", () => ToggleFavoritesBar(_profileRuntime));
        return menu;
    }

    private ContextMenu CreateFavoritesBarBackgroundContextMenu(BrowserProfileRuntime runtime)
    {
        var menu = CreateNeuraMenu(FavoritesBarContainer);
        AddContextAction(menu, "Abrir favoritos", () =>
        {
            if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab)
                OpenFavoritesManager(tab);
        });
        if (Tabs.SelectedItem is TabItem current && current.Tag is BrowserTab activeTab && !activeTab.IsPrivate && IsWebAddress(activeTab.Url))
            AddContextAction(menu, "Adicionar página aos favoritos", () => SaveFavorite(activeTab, activeTab.Url, activeTab.Title));
        AddContextAction(menu, runtime.ShowFavoritesBar ? "Ocultar barra de favoritos" : "Mostrar barra de favoritos", () => ToggleFavoritesBar(runtime));
        return menu;
    }

    private ContextMenu CreateFavoriteContextMenu(Button target, FavoriteEntry favorite)
    {
        var menu = CreateNeuraMenu(target);
        if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab sourceTab)
        {
            AddContextAction(menu, "Abrir", () => NavigateAddress(favorite.Url));
            AddContextAction(menu, "Abrir num novo separador", () => OpenAddressInNewTab(sourceTab, favorite.Url));
            AddContextAction(menu, "Abrir numa nova janela", () => OpenAddressInNewWindow(sourceTab, favorite.Url, privateWindow: sourceTab.IsPrivate));
            AddContextAction(menu, "Abrir numa janela privada", () => OpenAddressInNewWindow(sourceTab, favorite.Url, privateWindow: true));
            AddContextSeparator(menu);
            AddContextAction(menu, "Editar…", () => EditFavorite(sourceTab.ProfileRuntime, favorite));
            var moveMenu = new MenuItem { Header = "Mover para pasta", Foreground = Brushes.White };
            AddFavoriteFolderAction(moveMenu, "Sem pasta", () => MoveFavoriteToFolder(sourceTab.ProfileRuntime, favorite, ""));
            foreach (var folder in sourceTab.ProfileRuntime.FavoriteFolders.Order(StringComparer.CurrentCultureIgnoreCase))
            {
                var capturedFolder = folder;
                AddFavoriteFolderAction(moveMenu, folder, () => MoveFavoriteToFolder(sourceTab.ProfileRuntime, favorite, capturedFolder));
            }
            moveMenu.Items.Add(new Separator());
            AddFavoriteFolderAction(moveMenu, "+ Criar pasta e mover…", () => CreateFavoriteFolder(sourceTab.ProfileRuntime, favorite));
            menu.Items.Add(moveMenu);
            AddContextAction(menu, "Mover para o Lixo", () => RemoveFavorite(sourceTab.ProfileRuntime, favorite), foreground: new SolidColorBrush(Color.FromRgb(255, 153, 162)));
            AddContextSeparator(menu);
            AddContextAction(menu, "Favoritos…", () => OpenFavoritesManager(sourceTab));
            AddContextAction(menu, sourceTab.ProfileRuntime.ShowFavoritesBar ? "Ocultar barra de favoritos" : "Mostrar barra de favoritos", () => ToggleFavoritesBar(sourceTab.ProfileRuntime));
        }
        return menu;
    }

    private static void AddFavoriteFolderAction(MenuItem menu, string label, Action action)
    {
        var item = new MenuItem { Header = label, Foreground = Brushes.White };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void MoveFavoriteToFolder(BrowserProfileRuntime runtime, FavoriteEntry favorite, string folder)
    {
        favorite.Folder = folder;
        if (ReferenceEquals(runtime, _profileRuntime))
        {
            _selectedFavoriteFolder = string.IsNullOrEmpty(folder) ? null : folder;
            UpdateFavoritesFolderButton();
            RefreshFavoritesBar();
        }
        RefreshFavoritesPages(runtime);
        RequestSave();
        StatusText.Text = string.IsNullOrEmpty(folder) ? "Favorito movido para Sem pasta" : $"Favorito movido para {folder}";
    }

    private static void AddContextAction(ContextMenu menu, string header, Action action, bool enabled = true, Brush? foreground = null)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = enabled,
            Foreground = foreground ?? Brushes.White
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private static void AddContextSeparator(ContextMenu menu) =>
        menu.Items.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(35, 62, 86)), Margin = new Thickness(7, 4, 7, 4) });

    private void ToggleFavoritesBar(BrowserProfileRuntime? runtime)
    {
        if (runtime is null)
            return;
        runtime.ShowFavoritesBar = !runtime.ShowFavoritesBar;
        if (ReferenceEquals(runtime, _profileRuntime))
        {
            FavoritesBarContainer.Visibility = runtime.ShowFavoritesBar ? Visibility.Visible : Visibility.Collapsed;
            FavoritesBarContainer.ContextMenu = CreateFavoritesBarBackgroundContextMenu(runtime);
        }
        RequestSave();
        StatusText.Text = runtime.ShowFavoritesBar ? "Barra de favoritos exibida" : "Barra de favoritos ocultada";
    }

    private void OpenFavoritesManager(BrowserTab sourceTab) =>
        CreateTab(FavoritesPageUrl, "Favoritos", select: true, isPrivate: sourceTab.IsPrivate, profile: sourceTab.Profile, runtime: sourceTab.ProfileRuntime);

    private void RemoveFavorite(BrowserProfileRuntime runtime, FavoriteEntry favorite)
    {
        if (runtime is null || !runtime.Favorites.Remove(favorite))
            return;
        runtime.DeletedFavorites = MergeTombstones(runtime.DeletedFavorites, [new VaultTombstone { Key = FavoriteKey(favorite.Url), RemovedAt = DateTime.UtcNow }]);
        if (ReferenceEquals(runtime, _profileRuntime))
        {
            RefreshFavoritesBar();
            if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab activeTab)
                UpdateFavoriteButton(activeTab);
        }
        RefreshFavoritesPages(runtime);
        _vaultChangeVersion++;
        RequestSave();
        QueueVaultSave();
        StatusText.Text = "Favorito movido para o Lixo";
    }

    private void SaveFavorite(BrowserTab tab, string address, string title)
    {
        if (tab.IsPrivate)
        {
            StatusText.Text = "Favoritos não podem ser alterados em uma guia anônima";
            return;
        }
        if (!IsWebAddress(address))
            return;

        var runtime = tab.ProfileRuntime;
        if (runtime.Favorites.Any(item => string.Equals(item.Url, address, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = "Esta página já está nos favoritos";
            return;
        }
        var normalizedTitle = string.IsNullOrWhiteSpace(title) ? address : title.Trim();
        runtime.DeletedFavorites = runtime.DeletedFavorites.Where(item => !string.Equals(item.Key, FavoriteKey(address), StringComparison.OrdinalIgnoreCase)).ToList();
        runtime.Favorites.Add(new FavoriteEntry { Url = address, Title = normalizedTitle, AddedAt = DateTime.UtcNow, Folder = ReferenceEquals(runtime, _profileRuntime) ? _selectedFavoriteFolder ?? "" : "" });
        if (ReferenceEquals(runtime, _profileRuntime))
        {
            RefreshFavoritesBar();
            UpdateFavoriteButton(tab);
        }
        RefreshFavoritesPages(runtime);
        _vaultChangeVersion++;
        RequestSave();
        QueueVaultSave();
        StatusText.Text = "Página adicionada aos favoritos";
    }

    private void EditFavorite(BrowserProfileRuntime runtime, FavoriteEntry favorite)
    {
        var dialog = new Window
        {
            Title = "Editar favorito",
            Owner = this,
            Width = 500,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(8, 19, 33)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var layout = new StackPanel { Margin = new Thickness(20) };
        layout.Children.Add(new TextBlock { Text = "Nome", Foreground = new SolidColorBrush(Color.FromRgb(130, 161, 190)), Margin = new Thickness(0, 0, 0, 5) });
        var titleBox = new TextBox { Text = favorite.Title, Height = 34, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 12), Background = new SolidColorBrush(Color.FromRgb(6, 15, 26)), Foreground = Brushes.White, CaretBrush = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(38, 78, 116)) };
        layout.Children.Add(titleBox);
        layout.Children.Add(new TextBlock { Text = "Endereço", Foreground = new SolidColorBrush(Color.FromRgb(130, 161, 190)), Margin = new Thickness(0, 0, 0, 5) });
        var addressBox = new TextBox { Text = favorite.Url, Height = 34, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 16), Background = new SolidColorBrush(Color.FromRgb(6, 15, 26)), Foreground = Brushes.White, CaretBrush = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(38, 78, 116)) };
        layout.Children.Add(addressBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancelar", Padding = new Thickness(15, 7, 15, 7), Margin = new Thickness(0, 0, 8, 0), Background = new SolidColorBrush(Color.FromRgb(12, 31, 50)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(38, 78, 116)) };
        var save = new Button { Content = "Salvar", Padding = new Thickness(18, 7, 18, 7), Background = new SolidColorBrush(Color.FromRgb(28, 117, 190)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(70, 173, 242)) };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        save.Click += (_, _) =>
        {
            var addressText = addressBox.Text.Trim();
            if (!Uri.TryCreate(addressText, UriKind.Absolute, out var address) || !IsWebAddress(address.AbsoluteUri))
            {
                MessageBox.Show(dialog, "Digite um endereço completo começando com http:// ou https://.", "Endereço inválido", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var normalizedAddress = address.AbsoluteUri;
            if (runtime.Favorites.Any(item => !ReferenceEquals(item, favorite) && string.Equals(item.Url, normalizedAddress, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(dialog, "Esse endereço já existe nos favoritos deste perfil.", "Favorito duplicado", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            addressBox.Text = normalizedAddress;
            dialog.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        layout.Children.Add(buttons);
        var titleBar = new Grid { Height = 40, Background = new SolidColorBrush(Color.FromRgb(6, 15, 26)), Margin = new Thickness(1, 1, 1, 0) };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.Children.Add(new TextBlock { Text = "EDITAR FAVORITO", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(132, 173, 208)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) });
        var close = new Button { Content = "×", Width = 42, Background = Brushes.Transparent, Foreground = new SolidColorBrush(Color.FromRgb(173, 194, 214)), BorderThickness = new Thickness(0), FontSize = 17, Cursor = Cursors.Hand };
        close.Click += (_, _) => dialog.DialogResult = false;
        Grid.SetColumn(close, 1);
        titleBar.Children.Add(close);
        titleBar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) dialog.DragMove(); };
        var content = new DockPanel();
        DockPanel.SetDock(titleBar, Dock.Top);
        content.Children.Add(titleBar);
        content.Children.Add(layout);
        dialog.Content = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(35, 73, 107)), BorderThickness = new Thickness(1), Background = dialog.Background, Child = content };
        if (dialog.ShowDialog() != true)
            return;

        var previousAddress = favorite.Url;
        favorite.Title = string.IsNullOrWhiteSpace(titleBox.Text) ? favorite.Url : titleBox.Text.Trim();
        favorite.Url = addressBox.Text.Trim();
        if (!string.Equals(previousAddress, favorite.Url, StringComparison.OrdinalIgnoreCase))
        {
            runtime.DeletedFavorites = MergeTombstones(runtime.DeletedFavorites, [new VaultTombstone { Key = FavoriteKey(previousAddress), RemovedAt = DateTime.UtcNow }]);
            runtime.DeletedFavorites = runtime.DeletedFavorites.Where(item => !string.Equals(item.Key, FavoriteKey(favorite.Url), StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (ReferenceEquals(runtime, _profileRuntime))
        {
            RefreshFavoritesBar();
            if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab activeTab)
                UpdateFavoriteButton(activeTab);
        }
        RefreshFavoritesPages(runtime);
        _vaultChangeVersion++;
        RequestSave();
        QueueVaultSave();
        StatusText.Text = "Favorito atualizado";
    }

    private void RefreshFavoritesPages(BrowserProfileRuntime runtime)
    {
        foreach (var tab in _tabs.Where(item => ReferenceEquals(item.ProfileRuntime, runtime) && item.IsFavoritesPage && item.WebView is not null))
            tab.WebView!.CoreWebView2.NavigateToString(CreateFavoritesPageHtml(runtime));
    }

    private static bool IsWebAddress(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private void AddHistoryEntry(BrowserTab tab)
    {
        if (tab.IsPrivate || !IsWebAddress(tab.Url))
            return;
        var history = tab.ProfileRuntime.History;
        var title = tab.WebView?.CoreWebView2.DocumentTitle;
        history.Insert(0, new HistoryEntry
        {
            Url = tab.Url,
            Title = string.IsNullOrWhiteSpace(title) ? tab.Url : title,
            VisitedAt = DateTime.Now
        });
        if (history.Count > 5000)
            history.RemoveRange(5000, history.Count - 5000);
        RequestSave();
    }

    private void Gamer_Click(object sender, RoutedEventArgs e) => SetGamerMode(!_gamerMode);

    private async void AdBlock_Click(object sender, RoutedEventArgs e) => await ToggleAdBlockAsync();

    private async Task ToggleAdBlockAsync()
    {
        _adBlockEnabled = !_adBlockEnabled;
        var activeProfileId = _activeBrowserProfile.Id;
        foreach (var tab in _tabs.Where(item => item.Profile.Id == activeProfileId && item.WebView is not null))
        {
            var dataPath = GetWebViewDataPath(tab);
            if (!_adBlockStates.TryGetValue(dataPath, out var state))
                continue;
            if (state.Extension is not null)
            {
                try { await state.Extension.EnableAsync(tab.ProfileRuntime.AdBlockEnabled); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Debug.WriteLine($"Não foi possível alternar o bloqueador avançado: {ex}");
                    state.Extension = null;
                    state.FallbackActive = true;
                    ConfigureAdBlocking(tab, tab.WebView!.CoreWebView2, tab.ProfileRuntime.AdBlockEnabled);
                }
            }
            else if (state.FallbackActive)
                ConfigureAdBlocking(tab, tab.WebView!.CoreWebView2, tab.ProfileRuntime.AdBlockEnabled);
        }

        UpdateAdBlockButton();
        UpdateSiteAdBlockButton();
        StatusText.Text = _adBlockEnabled
            ? "Bloqueador ligado. Recarregue páginas abertas para aplicar em tudo."
            : "Bloqueio de anúncios desligado";
        RequestSave();
    }

    private async void SiteAdBlock_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;

        await ToggleSiteAdBlockForTabAsync(tab, GetSiteAdBlockAddress(tab));
    }

    private string? GetSiteAdBlockAddress(BrowserTab tab) => tab.IsSettingsPage
        ? tab.SettingsReturnUrl
        : tab.WebView?.CoreWebView2?.Source ?? tab.Url;

    private async Task ToggleSiteAdBlockForTabAsync(BrowserTab tab, string? address)
    {
        if (tab.IsPrivate || !tab.ProfileRuntime.AdBlockEnabled)
            return;

        var host = AdBlockRules.GetHostname(address);
        if (host is null)
            return;

        var profilePath = GetWebViewDataPath(tab);
        var state = _adBlockStates.TryGetValue(profilePath, out var profileState) ? profileState : null;
        if (state?.Resolved != true)
            return;

        var allowedSites = tab.ProfileRuntime.AdBlockAllowedSites;
        var allowedHost = AdBlockRules.FindAllowedSite(address, allowedSites);
        try
        {
            if (allowedHost is null)
            {
                if (state.Extension is not null)
                    await SetExtensionFilteringModeAsync(state.Extension, host, 0);
                foreach (var descendant in allowedSites.Where(savedHost =>
                    !string.Equals(savedHost, host, StringComparison.OrdinalIgnoreCase) &&
                    AdBlockRules.IsHostnameWithin(savedHost, host)).ToArray())
                    allowedSites.Remove(descendant);
                allowedSites.Add(host);
                StatusText.Text = $"Anúncios permitidos em {host} e subdomínios. Recarregue quando for seguro.";
            }
            else
            {
                if (state.Extension is not null)
                {
                    var mode = await SendAdBlockExtensionMessageAsync(state.Extension, new { what = "getDefaultFilteringMode" });
                    if (mode.ValueKind != JsonValueKind.Number || !mode.TryGetInt32(out var defaultMode))
                        throw new InvalidDataException("O uBlock Lite não retornou o modo padrão de filtragem.");
                    await SetExtensionFilteringModeAsync(state.Extension, allowedHost, defaultMode);
                }
                allowedSites.Remove(allowedHost);
                StatusText.Text = $"Bloqueio reativado em {allowedHost} e subdomínios. Recarregue quando for seguro.";
            }

            UpdateSiteAdBlockButton();
            RequestSave();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"Não foi possível mudar o bloqueio neste site: {ex}");
            StatusText.Text = $"Não foi possível alterar o bloqueio em {host}: {ex.Message}";
        }
    }

    private void UpdateSiteAdBlockButton()
    {
        if (SiteAdBlockButton is null || SiteAdBlockLabel is null || SiteAdBlockDescription is null)
            return;

        var tab = (Tabs.SelectedItem as TabItem)?.Tag as BrowserTab;
        var address = tab is null ? null : GetSiteAdBlockAddress(tab);
        var host = AdBlockRules.GetHostname(address);
        var allowedHost = tab?.IsPrivate == true ? null : AdBlockRules.FindAllowedSite(address, tab?.ProfileRuntime.AdBlockAllowedSites ?? _adBlockAllowedSites);
        var state = tab is { IsPrivate: false } && _adBlockStates.TryGetValue(GetWebViewDataPath(tab), out var profileState)
            ? profileState
            : null;
        var canChange = tab is { IsPrivate: false } && host is not null && tab.ProfileRuntime.AdBlockEnabled && state?.Resolved == true;

        SiteAdBlockButton.IsEnabled = canChange;
        SiteAdBlockButton.Foreground = new SolidColorBrush(!canChange
            ? Color.FromRgb(96, 116, 136)
            : allowedHost is null
                ? Color.FromRgb(105, 203, 255)
                : Color.FromRgb(255, 190, 91));
        SiteAdBlockLabel.Text = allowedHost is null ? "Desativar neste site" : "Ativar bloqueio neste site";
        SiteAdBlockDescription.Text = tab?.IsPrivate == true
            ? "Ajuste por site indisponível na guia anônima."
            : host is null
                ? "Abra um site para ajustar os anúncios."
            : tab?.ProfileRuntime.AdBlockEnabled != true
                    ? "Ligue o bloqueador geral para ajustar este site."
                    : state?.Resolved != true
                        ? "Aguardando o bloqueador ficar pronto…"
                        : allowedHost is null
                            ? $"Anúncios bloqueados em {host}; clique para permitir."
                            : $"Anúncios permitidos em {allowedHost} e subdomínios.";
        SiteAdBlockButton.ToolTip = tab?.IsPrivate == true
            ? "Controle de anúncios desta página: indisponível em guia anônima."
            : host is null
                ? "Controle de anúncios desta página: abra um site para desativar ou reativar o bloqueio."
                : tab?.ProfileRuntime.AdBlockEnabled != true
                    ? $"Controle de anúncios de {host}: ative o bloqueador geral em Configurações para desativar ou reativar nesta página."
                    : state?.Resolved != true
                        ? $"Controle de anúncios de {host}: o bloqueador está carregando."
                        : allowedHost is null
                            ? $"Anúncios bloqueados em {host}. Clique para desativar o bloqueio e permitir anúncios nesta página."
                            : $"Anúncios permitidos em {allowedHost}. Clique para reativar o bloqueio nesta página.";
    }

    private async Task SetExtensionFilteringModeAsync(CoreWebView2BrowserExtension extension, string hostname, int mode)
    {
        var effectiveMode = await SendAdBlockExtensionMessageAsync(extension, new { what = "setFilteringMode", hostname, level = mode });
        if (effectiveMode.ValueKind != JsonValueKind.Number || !effectiveMode.TryGetInt32(out var value) || value != mode)
            throw new InvalidOperationException("O uBlock Lite não aplicou o modo de filtragem solicitado.");
    }

    private async Task<JsonElement> SendAdBlockExtensionMessageAsync(CoreWebView2BrowserExtension extension, object request)
    {
        await _adBlockBridgeLock.WaitAsync();
        try
        {
            if (_environment is null)
                throw new InvalidOperationException("O perfil do navegador ainda não está pronto.");

            var bridge = _adBlockBridgeView;
            if (bridge is null)
            {
                bridge = new WebView2
                {
                    Width = 1,
                    Height = 1,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Visibility = Visibility.Hidden,
                    IsHitTestVisible = false,
                    Focusable = false
                };
                Grid.SetRow(bridge, 1);
                RootGrid.Children.Add(bridge);
                _adBlockBridgeView = bridge;
                await bridge.EnsureCoreWebView2Async(_environment);
            }

            var extensionUrl = $"chrome-extension://{extension.Id}/dashboard.html";
            if (!string.Equals(bridge.CoreWebView2.Source, extensionUrl, StringComparison.OrdinalIgnoreCase))
            {
                var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnNavigationCompleted(object? _, CoreWebView2NavigationCompletedEventArgs args) => navigation.TrySetResult(args.IsSuccess);
                bridge.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
                try
                {
                    bridge.CoreWebView2.Navigate(extensionUrl);
                    var completed = await Task.WhenAny(navigation.Task, Task.Delay(TimeSpan.FromSeconds(12)));
                    if (completed != navigation.Task || !await navigation.Task)
                        throw new InvalidOperationException("A página de controle do bloqueador não carregou.");
                }
                finally
                {
                    bridge.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                }
            }

            var requestJson = JsonSerializer.Serialize(request);
            var requestLiteral = JsonSerializer.Serialize(requestJson);
            var script = "window.__neuraFilterReply = ''; chrome.runtime.sendMessage(JSON.parse(" + requestLiteral + "), response => { const error = chrome.runtime.lastError; window.__neuraFilterReply = JSON.stringify({ response: response ?? null, error: error ? error.message : null }); }); true;";
            await bridge.CoreWebView2.ExecuteScriptAsync(script);

            for (var attempt = 0; attempt < 100; attempt++)
            {
                await Task.Delay(50);
                var rawReply = await bridge.CoreWebView2.ExecuteScriptAsync("window.__neuraFilterReply || ''");
                var reply = JsonSerializer.Deserialize<string>(rawReply);
                if (string.IsNullOrEmpty(reply))
                    continue;

                using var document = JsonDocument.Parse(reply);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                    throw new InvalidOperationException(error.GetString());
                if (root.TryGetProperty("response", out var response))
                    return response.Clone();
                using var nullDocument = JsonDocument.Parse("null");
                return nullDocument.RootElement.Clone();
            }

            throw new TimeoutException("O uBlock Lite não respondeu à alteração do site.");
        }
        finally
        {
            _adBlockBridgeLock.Release();
        }
    }

    private async Task DisposeAdBlockBridgeAsync()
    {
        await _adBlockBridgeLock.WaitAsync();
        try
        {
            if (_adBlockBridgeView is not { } bridge)
                return;
            _adBlockBridgeView = null;
            RootGrid.Children.Remove(bridge);
            try { bridge.Dispose(); } catch { }
        }
        finally
        {
            _adBlockBridgeLock.Release();
        }
    }

    private string GetWebViewDataPath(BrowserTab tab) => tab.IsPrivate
        ? tab.PrivateUserDataPath ?? throw new InvalidOperationException("O perfil temporário ainda não foi criado.")
        : Path.Combine(GetProfileDataDirectory(tab.UsesSharedGoogleProfile ? "default" : tab.Profile.Id), "Profile");

    private async Task<CoreWebView2Environment> EnsurePrivateEnvironmentAsync(BrowserTab tab)
    {
        Directory.CreateDirectory(PrivateSessionsPath);
        if (!_privateSessions.TryGetValue(tab.Profile.Id, out var session))
        {
            var profilePrivateDirectory = Path.Combine(PrivateSessionsPath, tab.Profile.Id);
            Directory.CreateDirectory(profilePrivateDirectory);
            var userDataPath = Path.Combine(profilePrivateDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(userDataPath);
            var owner = Process.GetCurrentProcess();
            var marker = $"{owner.Id}|{owner.StartTime.ToUniversalTime().Ticks}";
            await File.WriteAllTextAsync(Path.Combine(userDataPath, ".neura-owner"), marker, Encoding.UTF8);
            session = new PrivateBrowserSession { UserDataPath = userDataPath };
            _privateSessions[tab.Profile.Id] = session;
        }

        tab.PrivateUserDataPath = session.UserDataPath;
        if (session.Environment is null)
            session.Environment = await CreateBrowserEnvironmentAsync(session.UserDataPath);
        tab.PrivateEnvironment = session.Environment;
        if (_gamerMode)
            ApplyGamerPriority();
        return session.Environment;
    }

    private void CleanupStalePrivateProfiles()
    {
        if (!Directory.Exists(PrivateSessionsPath))
            return;

        foreach (var directory in Directory.EnumerateDirectories(PrivateSessionsPath))
        {
            var markerPath = Path.Combine(directory, ".neura-owner");
            var ownedByRunningProcess = false;
            try
            {
                var parts = File.ReadAllText(markerPath).Split('|');
                if (parts.Length == 2 && int.TryParse(parts[0], out var processId) && long.TryParse(parts[1], out var startTicks))
                {
                    using var owner = Process.GetProcessById(processId);
                    ownedByRunningProcess = owner.StartTime.ToUniversalTime().Ticks == startTicks;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }

            if (!ownedByRunningProcess)
                TryDeletePrivateDirectory(directory);
        }
    }

    private async Task EndPrivateSessionAsync(BrowserTab? endedTab = null, bool closeWindow = false)
    {
        var sessions = endedTab is not null
            ? _privateSessions.Where(pair => pair.Value.UserDataPath == endedTab.PrivateUserDataPath).ToList()
            : _privateSessions.ToList();
        if (sessions.Count == 0)
            return;

        foreach (var (profileId, session) in sessions)
        {
            var currentWindowStillInUse = !closeWindow && _tabs.Any(tab => tab.IsPrivate && tab.PrivateUserDataPath == session.UserDataPath);
            if (currentWindowStillInUse)
                continue;

            var otherWindowStillInUse = Application.Current.Windows.OfType<MainWindow>().Any(window =>
                window != this && window._tabs.Any(tab => tab.IsPrivate && tab.PrivateUserDataPath == session.UserDataPath));
            _privateSessions.Remove(profileId);
            if (otherWindowStillInUse)
            {
                continue;
            }

            _adBlockStates.Remove(session.UserDataPath);
            await Task.Delay(250);
            for (var attempt = 0; attempt < 8; attempt++)
            {
                if (TryDeletePrivateDirectory(session.UserDataPath))
                    break;
                await Task.Delay(500);
            }
        }
    }

    private static bool TryDeletePrivateDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task ConfigureAdBlockingAsync(BrowserTab tab, CoreWebView2 core, string dataPath)
    {
        var owner = tab.OwnerWindow;
        if (!owner._adBlockStates.TryGetValue(dataPath, out var state))
            owner._adBlockStates[dataPath] = state = new AdBlockProfileState();
        await tab.ProfileRuntime.AdBlockExtensionLock.WaitAsync();
        try
        {
            if (state.Extension is not null)
                return;
            if (state.Resolved)
            {
                if (state.FallbackActive)
                    ConfigureAdBlocking(tab, core, tab.ProfileRuntime.AdBlockEnabled);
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
                await extension.EnableAsync(tab.ProfileRuntime.AdBlockEnabled);
                state.Extension = extension;
                state.Resolved = true;
                state.FallbackActive = false;
                owner.UpdateAdBlockButton();
                owner.StatusText.Text = tab.ProfileRuntime.AdBlockEnabled ? "uBlock Origin Lite ativo" : "Bloqueio de anúncios desligado";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"O filtro avançado não ficou disponível: {ex}");
                state.Resolved = true;
                state.FallbackActive = true;
                ConfigureAdBlocking(tab, core, tab.ProfileRuntime.AdBlockEnabled);
                owner.UpdateAdBlockButton();
                owner.StatusText.Text = "Filtro avançado indisponível; usando a lista local básica";
            }
        }
        finally
        {
            tab.ProfileRuntime.AdBlockExtensionLock.Release();
        }
    }

    private async Task<CoreWebView2Environment> CreateBrowserEnvironmentAsync(string? dataPath = null)
    {
        var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true };
        return await CoreWebView2Environment.CreateAsync(null, dataPath ?? WebViewDataPath, options);
    }

    private Task<CoreWebView2Environment> GetProfileEnvironmentAsync(BrowserProfileRuntime runtime)
    {
        var dataPath = Path.Combine(GetProfileDataDirectory(runtime.ProfileId), "Profile");
        return runtime.EnsureEnvironmentAsync(() => CreateBrowserEnvironmentAsync(dataPath));
    }

    private static bool ShouldUseSharedGoogleProfile(BrowserTab tab, string? address) =>
        !tab.IsPrivate && tab.Profile.Id != "default" && tab.ProfileRuntime.ShareGoogleSession &&
        tab.OpenerTab is null && GoogleSessionSharing.IsGoogleAccountPage(address);

    private async Task RecreateTabForGoogleProfileAsync(BrowserTab tab, string address)
    {
        if (tab.IsClosed)
            return;

        var useShared = ShouldUseSharedGoogleProfile(tab, address);
        if (useShared == tab.UsesSharedGoogleProfile)
            return;

        try
        {
            tab.Url = address;
            tab.Title = GetAddressTitle(address);
            tab.TitleBlock.Text = tab.Title;
            tab.Item.ToolTip = tab.Title;
            DisposeTabWebView(tab);
            await EnsureTabLoadedAsync(tab);
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                StatusText.Text = useShared
                    ? "Google aberto com as contas do perfil Padrão"
                    : "Site aberto com os dados isolados deste perfil";
            RequestSave();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"Falha ao alternar o perfil de dados Google: {ex}");
            ShowTabPlaceholder(tab, "Não foi possível trocar o armazenamento desta página. Tente recarregar a aba.", showRetry: true);
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                StatusText.Text = "Não foi possível abrir esta página Google com o perfil compartilhado";
        }
    }

    private async Task ReconcileGoogleProfileRoutesAsync(string profileId)
    {
        var tabs = Application.Current.Windows.OfType<MainWindow>()
            .SelectMany(window => window._tabs)
            .Where(tab => !tab.IsClosed && !tab.IsPrivate &&
                string.Equals(tab.Profile.Id, profileId, StringComparison.OrdinalIgnoreCase) && IsWebAddress(tab.Url))
            .ToList();

        foreach (var tab in tabs)
        {
            var shouldUseShared = ShouldUseSharedGoogleProfile(tab, tab.Url);
            if (shouldUseShared != tab.UsesSharedGoogleProfile)
                await tab.OwnerWindow.RecreateTabForGoogleProfileAsync(tab, tab.Url);
        }
    }

    private bool HasOtherWindowForProfile(string profileId) =>
        Application.Current.Windows.OfType<MainWindow>().Any(window =>
            window != this && !window._closeAfterSave &&
            window._tabs.Any(tab => string.Equals(tab.Profile.Id, profileId, StringComparison.OrdinalIgnoreCase)));

    private bool HasOtherWindowForAnyProfile() =>
        Application.Current.Windows.OfType<MainWindow>().Any(window =>
            window != this && !window._closeAfterSave && window._ready &&
            window._tabs.Any(otherTab => _tabs.Any(tab => string.Equals(tab.Profile.Id, otherTab.Profile.Id, StringComparison.OrdinalIgnoreCase))));

    private void ConfigureAdBlocking(BrowserTab tab, CoreWebView2 core, bool enabled)
    {
        foreach (var filter in AdBlockRules.RequestFilters)
        {
            if (enabled)
                core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.Document);
            else
                core.RemoveWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.Document);
        }

        if (tab.AdBlockResourceRequestedHandler is not null)
            core.WebResourceRequested -= tab.AdBlockResourceRequestedHandler;
        if (enabled)
        {
            tab.AdBlockResourceRequestedHandler = (_, args) => tab.OwnerWindow.OnAdBlockWebResourceRequested(core, args);
            core.WebResourceRequested += tab.AdBlockResourceRequestedHandler;
        }
        else
            tab.AdBlockResourceRequestedHandler = null;
    }

    private void OnAdBlockWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (sender is not CoreWebView2 core || !AdBlockRules.ShouldBlock(args.Request.Uri))
            return;
        var tab = _tabs.FirstOrDefault(item => !item.IsPrivate && ReferenceEquals(item.WebView?.CoreWebView2, core));
        if (tab is not null && AdBlockRules.FindAllowedSite(core.Source, tab.ProfileRuntime.AdBlockAllowedSites) is not null)
            return;
        args.Response = core.Environment.CreateWebResourceResponse(Stream.Null, 204, "No Content", "");
    }

    private void UpdateAdBlockButton()
    {
        var activeTab = (Tabs.SelectedItem as TabItem)?.Tag as BrowserTab;
        var activeDataPath = activeTab?.IsPrivate == true ? activeTab.PrivateUserDataPath : activeTab is null ? WebViewDataPath : GetWebViewDataPath(activeTab);
        var state = activeDataPath is not null && _adBlockStates.TryGetValue(activeDataPath, out var profileState)
            ? profileState
            : null;
        AdBlockLabel.Text = _adBlockEnabled ? "Bloqueador: ON" : "Bloqueador: OFF";
        AdBlockLabel.Foreground = _adBlockEnabled
            ? new SolidColorBrush(Color.FromRgb(112, 210, 163))
            : new SolidColorBrush(Color.FromRgb(184, 201, 218));
        AdBlockDescription.Text = state?.Resolved != true
            ? "Carregando listas de anúncios…"
            : state.Extension is not null
                ? _adBlockEnabled ? "Filtros uBlock Lite e EasyList ativos." : "Filtros de anúncios pausados."
                : _adBlockEnabled ? "Lista local básica ativa (modo compatível)." : "Anúncios serão carregados normalmente.";
        AdBlockButton.ToolTip = state?.Extension is not null
            ? "Bloqueio integrado com uBlock Origin Lite, EasyList, EasyPrivacy e regras de privacidade. As listas acompanham os lançamentos do Neura Play. Anúncios servidos pelo próprio site ainda podem passar; vídeos de recompensa podem ser afetados."
            : "Ative ou desative o bloqueio básico local. Alguns anúncios integrados ao site ainda podem aparecer; vídeos de recompensa podem ser afetados.";
        UpdateSiteAdBlockButton();
    }

    private void QueueVaultSave()
    {
        if (_masterPassword is not null)
            _ = SaveVaultLocallyAsync(showStatus: false);
    }

    private void PasswordAutosave_Click(object sender, RoutedEventArgs e)
    {
        _passwordAutosaveEnabled = !_passwordAutosaveEnabled;
        foreach (var tab in _tabs.Where(tab => tab.Profile.Id == _activeBrowserProfile.Id))
        {
            if (tab.WebView is not null)
                tab.WebView.CoreWebView2.Settings.IsPasswordAutosaveEnabled = !tab.IsPrivate && tab.ProfileRuntime.PasswordAutosaveEnabled;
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

    private async Task LoadVaultStateAsync(BrowserProfileRuntime runtime)
    {
        var dataDirectory = GetProfileDataDirectory(runtime.ProfileId);
        var vaultPath = Path.Combine(dataDirectory, "vault-local.npvault");
        try
        {
            runtime.MasterPassword = ReadCachedMasterPassword(runtime.ProfileId);
            if (runtime.MasterPassword is not null && File.Exists(vaultPath))
            {
                var localVault = await CloudVaultStore.LoadAsync(vaultPath, runtime.MasterPassword);
                var merged = CloudVaultStore.MergePayloads(runtime.ProfileId, [new CloudVaultPayload
                {
                    Favorites = runtime.Favorites.ToList(),
                    Passwords = runtime.VaultPasswords.ToList(),
                    DeletedFavorites = runtime.DeletedFavorites.ToList(),
                    DeletedPasswords = runtime.DeletedPasswords.ToList()
                }, localVault]);
                runtime.Favorites = merged.Favorites;
                runtime.VaultPasswords = merged.Passwords;
                runtime.DeletedFavorites = merged.DeletedFavorites;
                runtime.DeletedPasswords = merged.DeletedPasswords;
            }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or InvalidDataException or Win32Exception or JsonException)
        {
            runtime.MasterPassword = null;
            runtime.VaultPasswords = [];
            if (_profileRuntime?.ProfileId == runtime.ProfileId)
                StatusText.Text = "Cofre local bloqueado ou danificado; verifique a senha mestra ou restaure um backup";
        }
    }

    private string? ReadCachedMasterPassword(string profileId)
    {
        var masterPasswordPath = Path.Combine(GetProfileDataDirectory(profileId), "vault-master.dpapi");
        if (!File.Exists(masterPasswordPath))
            return null;
        var protectedBytes = File.ReadAllBytes(masterPasswordPath);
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
            Directory.CreateDirectory(ProfileDataDirectory);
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
            Icon = Icon,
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
                ? "Crie uma senha mestra de pelo menos 12 caracteres. Guarde-a em um local seguro. Se esquecê-la, o cofre e os backups não poderão ser recuperados."
                : "Digite a senha mestra que protege o cofre neste perfil.",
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
        var cancel = MakeVaultButton("Cancelar");
        cancel.IsCancel = true;
        var accept = MakeVaultButton(creating ? "Criar cofre" : "Desbloquear", primary: true);
        accept.IsDefault = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        panel.Children.Add(buttons);
        dialog.Content = WrapNeuraDialog(dialog, creating ? "Criar cofre" : "Desbloquear cofre", panel);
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
            return File.Exists(LocalVaultPath) || await SaveVaultLocallyAsync(showStatus: true);

        var hasExistingVault = File.Exists(LocalVaultPath);
        var password = PromptVaultMasterPassword(creating: !hasExistingVault);
        if (password is null)
            return false;

        CloudVaultPayload? verifiedPayload = null;
        if (hasExistingVault)
        {
            try
            {
                verifiedPayload = await CloudVaultStore.LoadAsync(LocalVaultPath, password);
            }
            catch (Exception ex) when (ex is CryptographicException or InvalidDataException or JsonException or IOException)
            {
                MessageBox.Show(this, "A senha mestra não abriu o cofre local. Confira a senha ou use Restaurar backup.", "Cofre bloqueado", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            if (!File.Exists(LocalVaultPath))
                await SaveVaultLocallyAsync(showStatus: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or InvalidDataException or Win32Exception or JsonException)
        {
            _masterPassword = null;
            MessageBox.Show(this, $"Não foi possível desbloquear o cofre: {ex.Message}", "Cofre", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private CloudVaultPayload CreateCurrentVaultPayload() => new()
    {
        DeviceId = _activeBrowserProfile.Id,
        Favorites = _favorites.ToList(),
        Passwords = _vaultPasswords.ToList(),
        DeletedFavorites = _deletedFavorites.ToList(),
        DeletedPasswords = _deletedPasswords.ToList()
    };

    private async Task<bool> SaveVaultLocallyAsync(bool showStatus)
    {
        await _vaultSaveLock.WaitAsync();
        try
        {
            var profileId = _activeBrowserProfile.Id;
            var vaultPath = LocalVaultPath;
            var masterPassword = _masterPassword;
            if (string.IsNullOrEmpty(masterPassword))
                return false;

            while (true)
            {
                if (!string.Equals(profileId, _activeBrowserProfile.Id, StringComparison.OrdinalIgnoreCase))
                    return true;
                var changeVersion = _vaultChangeVersion;
                var payloads = new List<CloudVaultPayload> { CreateCurrentVaultPayload() };
                if (File.Exists(vaultPath))
                    payloads.Add(await CloudVaultStore.LoadAsync(vaultPath, masterPassword));
                var merged = CloudVaultStore.MergePayloads(profileId, payloads);
                await CloudVaultStore.SaveAsync(vaultPath, merged, masterPassword);
                if (!string.Equals(profileId, _activeBrowserProfile.Id, StringComparison.OrdinalIgnoreCase))
                    return true;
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
                    StatusText.Text = $"Cofre local salvo · {_favorites.Count} favoritos · {_vaultPasswords.Count} senhas";
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or JsonException or Win32Exception)
        {
            if (showStatus)
                StatusText.Text = $"Falha ao salvar o cofre local: {ex.Message}";
            return false;
        }
        finally
        {
            _vaultSaveLock.Release();
        }
    }

    private void MergeVaultPayload(CloudVaultPayload payload)
    {
        var merged = CloudVaultStore.MergePayloads(_activeBrowserProfile.Id, [new CloudVaultPayload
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
        if (await EnsureVaultUnlockedAsync())
            ShowVaultWindow();
    }

    private async void ExportVaultBackup_Click(object sender, RoutedEventArgs e) => await ExportVaultBackupAsync(this);
    private async void RestoreVaultBackup_Click(object sender, RoutedEventArgs e) => await RestoreVaultBackupAsync(this);

    private async Task ExportVaultBackupAsync(Window owner)
    {
        if (!await EnsureVaultUnlockedAsync())
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Salvar backup criptografado do Neura Play",
            Filter = "Backup criptografado do Neura Play (*.npvault)|*.npvault",
            DefaultExt = ".npvault",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"NeuraPlay-backup-{DateTime.Now:yyyyMMdd-HHmmss}.npvault"
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        try
        {
            var payload = CloudVaultStore.MergePayloads(_activeBrowserProfile.Id, [CreateCurrentVaultPayload()]);
            await CloudVaultStore.SaveAsync(dialog.FileName, payload, _masterPassword!);
            StatusText.Text = "Backup criptografado exportado";
            MessageBox.Show(owner,
                "Backup salvo e criptografado com a senha mestra do Cofre Neura. Você pode enviar o arquivo .npvault pelo site do Google Drive e baixá-lo no outro PC. Para restaurar, use essa mesma senha mestra. O arquivo não contém cookies nem sessões de sites.",
                "Backup exportado", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or JsonException or Win32Exception)
        {
            MessageBox.Show(owner, $"Não foi possível exportar o backup: {ex.Message}", "Backup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RestoreVaultBackupAsync(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecione um backup do Neura Play",
            Filter = "Backup criptografado do Neura Play (*.npvault)|*.npvault|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        var backupPassword = PromptBackupPassword(owner);
        if (backupPassword is null)
            return;

        try
        {
            var backupPayload = await CloudVaultStore.LoadAsync(dialog.FileName, backupPassword);
            var localPassword = _masterPassword;
            CloudVaultPayload? localPayload = null;

            if (File.Exists(LocalVaultPath))
            {
                if (localPassword is null)
                    localPassword = PromptVaultMasterPassword(creating: false);
                if (localPassword is null)
                    return;
                localPayload = await CloudVaultStore.LoadAsync(LocalVaultPath, localPassword);
            }
            else
            {
                localPassword ??= backupPassword;
            }

            await _vaultSaveLock.WaitAsync();
            try
            {
                var payloads = new List<CloudVaultPayload> { CreateCurrentVaultPayload(), backupPayload };
                if (localPayload is not null)
                    payloads.Add(localPayload);
                var merged = CloudVaultStore.MergePayloads(_activeBrowserProfile.Id, payloads);

                // Write first; only replace the in-memory browser data after the encrypted local save succeeds.
                await CloudVaultStore.SaveAsync(LocalVaultPath, merged, localPassword);
                CacheMasterPassword(localPassword);
                _masterPassword = localPassword;
                _favorites = merged.Favorites;
                _vaultPasswords = merged.Passwords;
                _deletedFavorites = merged.DeletedFavorites;
                _deletedPasswords = merged.DeletedPasswords;
                _vaultChangeVersion++;
                UpdatePasswordFillButton();
                RefreshFavoritesBar();
                if (Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab tab)
                    UpdateFavoriteButton(tab);
                RequestSave();
                StatusText.Text = $"Backup restaurado · {_favorites.Count} favoritos · {_vaultPasswords.Count} senhas";
                MessageBox.Show(owner,
                    "Os dados do backup foram mesclados com os dados locais e salvos neste perfil. Para abrir o arquivo em outro PC, envie o .npvault manualmente e use a senha mestra do backup.",
                    "Backup restaurado", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            finally
            {
                _vaultSaveLock.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or JsonException or Win32Exception)
        {
            MessageBox.Show(owner, $"Não foi possível restaurar o backup. Confira a senha mestra e tente novamente.\n\n{ex.Message}", "Restaurar backup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string? PromptBackupPassword(Window owner)
    {
        var dialog = new Window
        {
            Title = "Desbloquear backup",
            Icon = Icon,
            Owner = owner,
            Width = 430,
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
            Text = "Digite a senha mestra usada para criar este arquivo. O Neura Play não consegue recuperá-la.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(171, 190, 208)),
            Margin = new Thickness(0, 0, 0, 12)
        });
        var password = new PasswordBox
        {
            Padding = new Thickness(10, 8, 10, 8),
            FontSize = 14,
            Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 74, 108))
        };
        panel.Children.Add(password);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = MakeVaultButton("Cancelar");
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        var accept = MakeVaultButton("Abrir backup", primary: true);
        accept.IsDefault = true;
        accept.Click += (_, _) =>
        {
            if (password.Password.Length > 0)
                dialog.DialogResult = true;
        };
        buttons.Children.Add(accept);
        panel.Children.Add(buttons);
        dialog.Content = WrapNeuraDialog(dialog, "Desbloquear backup", panel);
        password.Focus();
        return dialog.ShowDialog() == true ? password.Password : null;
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
            await SaveVaultLocallyAsync(showStatus: true);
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
            Icon = Icon,
            Owner = this,
            Width = 900,
            Height = 620,
            MinWidth = 720,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        var root = new Grid { Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ApplyNeuraWindowChrome(window, root, "Cofre Neura Play");

        var body = new Grid { Margin = new Thickness(18) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var list = new ListBox
        {
            Background = new SolidColorBrush(Color.FromRgb(7, 17, 28)),
            Foreground = new SolidColorBrush(Color.FromRgb(229, 239, 248)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(29, 56, 85)),
            BorderThickness = new Thickness(1),
            FontSize = 12,
            Padding = new Thickness(5),
            ItemsSource = _vaultPasswords
        };
        if (TryFindResource("NeuraDarkScrollBar") is Style scrollBarStyle)
            list.Resources[typeof(ScrollBar)] = scrollBarStyle;
        var credentialStyle = new Style(typeof(ListBoxItem));
        credentialStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(220, 234, 247))));
        credentialStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        credentialStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        credentialStyle.Setters.Add(new Setter(Control.MarginProperty, new Thickness(1, 1, 1, 2)));
        credentialStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var credentialTemplate = new ControlTemplate(typeof(ListBoxItem));
        var credentialBorder = new FrameworkElementFactory(typeof(Border));
        credentialBorder.Name = "CredentialBorder";
        credentialBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        credentialBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        var credentialContent = new FrameworkElementFactory(typeof(ContentPresenter));
        credentialContent.SetValue(ContentPresenter.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        credentialContent.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        credentialBorder.AppendChild(credentialContent);
        credentialTemplate.VisualTree = credentialBorder;
        var credentialHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        credentialHover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(14, 37, 59)), "CredentialBorder"));
        credentialTemplate.Triggers.Add(credentialHover);
        var credentialSelected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        credentialSelected.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(17, 51, 80)), "CredentialBorder"));
        credentialSelected.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        credentialTemplate.Triggers.Add(credentialSelected);
        credentialStyle.Setters.Add(new Setter(Control.TemplateProperty, credentialTemplate));
        list.ItemContainerStyle = credentialStyle;
        list.ItemTemplate = new DataTemplate(typeof(VaultCredential));
        var credentialText = new FrameworkElementFactory(typeof(TextBlock));
        credentialText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(VaultCredential.DisplayLabel)));
        credentialText.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        credentialText.SetValue(TextBlock.ToolTipProperty, new System.Windows.Data.Binding(nameof(VaultCredential.DisplayLabel)));
        list.ItemTemplate.VisualTree = credentialText;

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var copyUser = MakeVaultButton("Copiar usuário");
        var copyPassword = MakeVaultButton("Copiar senha", primary: true);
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
            await SaveVaultLocallyAsync(showStatus: true);
        };
        footer.Children.Add(copyUser);
        footer.Children.Add(copyPassword);
        footer.Children.Add(remove);
        Grid.SetRow(toolbar, 0);
        Grid.SetRow(list, 1);
        Grid.SetRow(footer, 3);
        body.Children.Add(toolbar);
        body.Children.Add(list);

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
                await SaveVaultLocallyAsync(showStatus: true);
            }
        };
        var export = MakeVaultButton("Exportar backup");
        export.Click += async (_, _) => await ExportVaultBackupAsync(window);
        var restore = MakeVaultButton("Restaurar backup");
        restore.Click += async (_, _) => await RestoreVaultBackupAsync(window);
        toolbar.Children.Add(add);
        toolbar.Children.Add(import);
        toolbar.Children.Add(export);
        toolbar.Children.Add(restore);
        var info = new TextBlock
        {
            Text = "Favoritos e senhas são salvos localmente e o backup .npvault é criptografado com a senha mestra. Envie o arquivo manualmente pelo site do Google Drive e restaure no outro PC. Não inclui cookies nem sessões de sites.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(124, 148, 171)),
            FontSize = 11,
            LineHeight = 17,
            Margin = new Thickness(12, 9, 12, 9)
        };
        var infoPanel = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(9, 24, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(28, 54, 79)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(0, 12, 0, 0),
            Child = info
        };
        Grid.SetRow(infoPanel, 2);
        body.Children.Add(infoPanel);
        window.Content = root;
        window.ShowDialog();
    }

    private static Grid WrapNeuraDialog(Window window, string heading, UIElement body)
    {
        var root = new Grid { Background = new SolidColorBrush(Color.FromRgb(5, 11, 19)) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ApplyNeuraWindowChrome(window, root, heading);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        return root;
    }

    private static void ApplyNeuraWindowChrome(Window window, Grid root, string heading)
    {
        window.WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 42,
            ResizeBorderThickness = new Thickness(6),
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        var caption = new Grid { Background = new SolidColorBrush(Color.FromRgb(9, 19, 33)) };
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = "◉   " + heading,
            Foreground = new SolidColorBrush(Color.FromRgb(223, 237, 250)),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        caption.Children.Add(title);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Button CaptionButton(string label, string tip, Action action, bool close = false)
        {
            var button = new Button
            {
                Content = label,
                ToolTip = tip,
                Width = 44,
                Height = 42,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromRgb(185, 204, 222)),
                FontSize = label == "×" ? 18 : 13,
                Cursor = Cursors.Hand,
                Template = BuildVaultButtonTemplate()
            };
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromRgb(close ? (byte)145 : (byte)22, close ? (byte)39 : (byte)47, close ? (byte)51 : (byte)71));
            button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
            button.Click += (_, _) => action();
            return button;
        }
        controls.Children.Add(CaptionButton("—", "Minimizar", () => window.WindowState = WindowState.Minimized));
        controls.Children.Add(CaptionButton("□", "Maximizar", () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
        controls.Children.Add(CaptionButton("×", "Fechar", window.Close, close: true));
        Grid.SetColumn(controls, 1);
        caption.Children.Add(controls);
        Grid.SetRow(caption, 0);
        root.Children.Add(caption);
    }

    private static ControlTemplate BuildVaultButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "VaultButtonBorder";
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(ContentPresenter.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.AppendChild(content);
        template.VisualTree = border;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(20, 50, 77)), "VaultButtonBorder"));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        template.Triggers.Add(hover);
        var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(25, 69, 105)), "VaultButtonBorder"));
        template.Triggers.Add(pressed);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(9, 20, 32)), "VaultButtonBorder"));
        disabled.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(27, 43, 58)), "VaultButtonBorder"));
        disabled.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(93, 115, 137))));
        template.Triggers.Add(disabled);
        return template;
    }

    private static Button MakeVaultButton(string text, bool primary = false) => new()
    {
        Content = text,
        Padding = new Thickness(12, 7, 12, 7),
        Margin = new Thickness(0, 0, 8, 6),
        MinHeight = 36,
        Background = primary ? new SolidColorBrush(Color.FromRgb(21, 103, 181)) : new SolidColorBrush(Color.FromRgb(12, 31, 51)),
        Foreground = new SolidColorBrush(Color.FromRgb(219, 234, 247)),
        BorderBrush = primary ? new SolidColorBrush(Color.FromRgb(52, 144, 225)) : new SolidColorBrush(Color.FromRgb(35, 72, 106)),
        BorderThickness = new Thickness(1),
        Cursor = Cursors.Hand,
        Template = BuildVaultButtonTemplate()
    };

    private Task<bool> AddVaultCredentialAsync(Window owner)
    {
        var dialog = new Window
        {
            Title = "Adicionar senha ao cofre",
            Icon = Icon,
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
        var cancel = MakeVaultButton("Cancelar");
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        var save = MakeVaultButton("Salvar", primary: true);
        save.IsDefault = true;
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        dialog.Content = WrapNeuraDialog(dialog, "Adicionar senha", panel);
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

    private void Downloads_Click(object sender, RoutedEventArgs e) => ShowDownloads();

    private void OnDownloadStarting(BrowserTab tab, CoreWebView2DownloadStartingEventArgs args)
    {
        try
        {
            var operation = args.DownloadOperation;
            var downloadsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(downloadsDirectory);
            var suggestedName = Path.GetFileName(args.ResultFilePath);
            if (string.IsNullOrWhiteSpace(suggestedName))
                suggestedName = Path.GetFileName(new Uri(operation.Uri).LocalPath);
            if (string.IsNullOrWhiteSpace(suggestedName))
                suggestedName = "download";
            foreach (var invalid in Path.GetInvalidFileNameChars())
                suggestedName = suggestedName.Replace(invalid, '_');
            var target = Path.Combine(downloadsDirectory, suggestedName);
            var stem = Path.GetFileNameWithoutExtension(target);
            var extension = Path.GetExtension(target);
            for (var suffix = 1; File.Exists(target) || _downloads.Any(item => string.Equals(item.FilePath, target, StringComparison.OrdinalIgnoreCase)); suffix++)
                target = Path.Combine(downloadsDirectory, $"{stem} ({suffix}){extension}");

            args.ResultFilePath = target;
            args.Handled = true;
            var entry = new DownloadEntry
            {
                Operation = operation,
                FilePath = target,
                Source = operation.Uri,
                StartedAt = DateTime.Now
            };
            _downloads.Insert(0, entry);
            operation.BytesReceivedChanged += (_, _) => Dispatcher.BeginInvoke(new Action(UpdateDownloadRows));
            operation.StateChanged += (_, _) => Dispatcher.BeginInvoke(new Action(BuildDownloadRows));
            BuildDownloadRows();
            StatusText.Text = $"Baixando {Path.GetFileName(target)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException or COMException)
        {
            Debug.WriteLine($"Não foi possível iniciar o download: {ex}");
            args.Cancel = true;
            if (ReferenceEquals(Tabs.SelectedItem, tab.Item))
                StatusText.Text = "Não foi possível preparar a pasta de downloads";
        }
    }

    private void ShowDownloads()
    {
        if (_downloadsWindow is { IsVisible: true } open)
        {
            open.Activate();
            return;
        }

        var window = new Window
        {
            Title = "Downloads · Neura Play",
            Owner = this,
            Width = 760,
            Height = 520,
            MinWidth = 620,
            MinHeight = 360,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(6, 13, 23)),
            Foreground = new SolidColorBrush(Color.FromRgb(237, 244, 252)),
            FontFamily = new FontFamily("Segoe UI")
        };
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 36, ResizeBorderThickness = new Thickness(6), CornerRadius = new CornerRadius(0), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        _downloadsWindow = window;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var titlebar = new Grid { Background = new SolidColorBrush(Color.FromRgb(9, 19, 33)) };
        titlebar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titlebar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titlebarLabel = new TextBlock { Text = "NEURA  |  DOWNLOADS", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(112, 206, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        titlebar.Children.Add(titlebarLabel);
        var closeWindow = new Button { Content = "×", Width = 44, Height = 36, FontSize = 18, Foreground = new SolidColorBrush(Color.FromRgb(190, 205, 220)), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Fechar downloads" };
        WindowChrome.SetIsHitTestVisibleInChrome(closeWindow, true);
        closeWindow.Click += (_, _) => window.Close();
        Grid.SetColumn(closeWindow, 1);
        titlebar.Children.Add(closeWindow);
        root.Children.Add(titlebar);
        var content = new Grid { Margin = new Thickness(18, 14, 18, 18) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(content, 1);
        root.Children.Add(content);
        var title = new TextBlock { Text = "Downloads", FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(title);
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 12) };
        Grid.SetRow(toolbar, 1);
        var folder = MakeDownloadsButton("Abrir pasta");
        folder.Click += (_, _) => OpenDownloadsFolder();
        toolbar.Children.Add(folder);
        var clear = MakeDownloadsButton("Limpar concluídos");
        clear.Margin = new Thickness(8, 0, 0, 0);
        clear.Click += (_, _) =>
        {
            foreach (var item in _downloads.ToArray())
            {
                try
                {
                    if (item.Operation.State == CoreWebView2DownloadState.Completed || item.Cancelled)
                        _downloads.Remove(item);
                }
                catch (COMException) { _downloads.Remove(item); }
            }
            BuildDownloadRows();
        };
        toolbar.Children.Add(clear);
        content.Children.Add(toolbar);
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _downloadsRows = new StackPanel();
        scroller.Content = _downloadsRows;
        Grid.SetRow(scroller, 2);
        content.Children.Add(scroller);
        window.Content = root;
        window.Closed += (_, _) => { if (ReferenceEquals(_downloadsWindow, window)) { _downloadsWindow = null; _downloadsRows = null; _downloadUiTimer.Stop(); } };
        BuildDownloadRows();
        _downloadUiTimer.Start();
        window.Show();
    }

    private static Button MakeDownloadsButton(string label) => new()
    {
        Content = label,
        Padding = new Thickness(12, 7, 12, 7),
        Background = new SolidColorBrush(Color.FromRgb(14, 33, 52)),
        Foreground = new SolidColorBrush(Color.FromRgb(222, 239, 252)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(36, 76, 111)),
        BorderThickness = new Thickness(1),
        Cursor = Cursors.Hand
    };

    private void BuildDownloadRows()
    {
        if (_downloadsRows is null)
            return;
        _downloadsRows.Children.Clear();
        if (_downloads.Count == 0)
        {
            _downloadsRows.Children.Add(new TextBlock { Text = "Seus downloads aparecerão aqui.", Foreground = new SolidColorBrush(Color.FromRgb(142, 164, 186)), Margin = new Thickness(4, 18, 4, 4) });
            return;
        }

        foreach (var entry in _downloads)
        {
            var card = new Border { Background = new SolidColorBrush(Color.FromRgb(10, 25, 40)), BorderBrush = new SolidColorBrush(Color.FromRgb(31, 58, 82)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = Path.GetFileName(entry.FilePath), FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            var status = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(150, 177, 201)), FontSize = 11, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            var progress = new ProgressBar { Height = 5, Margin = new Thickness(0, 8, 18, 0), Minimum = 0, Maximum = 100, Foreground = new SolidColorBrush(Color.FromRgb(67, 166, 255)), Background = new SolidColorBrush(Color.FromRgb(24, 42, 58)) };
            entry.StatusText = status;
            entry.ProgressBar = progress;
            details.Children.Add(name);
            details.Children.Add(status);
            details.Children.Add(progress);
            grid.Children.Add(details);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(actions, 1);
            if (entry.Operation.State == CoreWebView2DownloadState.InProgress)
            {
                var pause = MakeDownloadsButton("Pausar");
                pause.Margin = new Thickness(0, 0, 6, 0);
                pause.Click += (_, _) => { try { entry.Operation.Pause(); entry.Paused = true; BuildDownloadRows(); } catch (COMException) { } };
                actions.Children.Add(pause);
                var cancel = MakeDownloadsButton("Cancelar");
                cancel.Click += (_, _) => { try { entry.Cancelled = true; entry.Operation.Cancel(); BuildDownloadRows(); } catch (COMException) { } };
                actions.Children.Add(cancel);
            }
            else if (entry.Operation.State == CoreWebView2DownloadState.Interrupted && entry.Operation.CanResume && !entry.Cancelled)
            {
                var resume = MakeDownloadsButton("Retomar");
                resume.Margin = new Thickness(0, 0, 6, 0);
                resume.Click += (_, _) => { try { entry.Operation.Resume(); entry.Paused = false; BuildDownloadRows(); } catch (COMException) { } };
                actions.Children.Add(resume);
                var cancel = MakeDownloadsButton("Cancelar");
                cancel.Click += (_, _) => { try { entry.Cancelled = true; entry.Operation.Cancel(); BuildDownloadRows(); } catch (COMException) { } };
                actions.Children.Add(cancel);
            }
            else if (entry.Operation.State == CoreWebView2DownloadState.Completed)
            {
                var open = MakeDownloadsButton("Abrir arquivo");
                open.Click += (_, _) => OpenDownloadedFile(entry.FilePath);
                actions.Children.Add(open);
            }
            grid.Children.Add(actions);
            card.Child = grid;
            _downloadsRows.Children.Add(card);
        }
        UpdateDownloadRows();
    }

    private void UpdateDownloadRows()
    {
        foreach (var entry in _downloads)
        {
            if (entry.StatusText is null || entry.ProgressBar is null)
                continue;
            try
            {
                var operation = entry.Operation;
                var received = operation.BytesReceived;
                var total = operation.TotalBytesToReceive.GetValueOrDefault();
                entry.ProgressBar.IsIndeterminate = operation.State == CoreWebView2DownloadState.InProgress && total <= 0;
                entry.ProgressBar.Value = total > 0 ? Math.Clamp(received * 100d / total, 0, 100) : 0;
                entry.StatusText.Text = entry.Cancelled ? "Cancelado" : operation.State switch
                {
                    CoreWebView2DownloadState.Completed => "Concluído",
                    CoreWebView2DownloadState.InProgress => $"Baixando · {FormatByteCount(received)} de {(total > 0 ? FormatByteCount(total) : "tamanho desconhecido")}",
                    _ when entry.Paused => $"Pausado · {FormatByteCount(received)} baixados",
                    _ => $"Interrompido · {operation.InterruptReason}"
                };
            }
            catch (COMException) { entry.StatusText.Text = "Download indisponível"; }
        }
    }

    private static string FormatByteCount(long bytes)
    {
        bytes = Math.Max(0, bytes);
        return bytes < 1024 * 1024 ? $"{bytes / 1024d:0} KB" : $"{bytes / (1024d * 1024d):0.0} MB";
    }

    private static string FormatByteCount(ulong bytes) => bytes < 1024 * 1024 ? $"{bytes / 1024d:0} KB" : $"{bytes / (1024d * 1024d):0.0} MB";

    private static void OpenDownloadedFile(string path)
    {
        try { if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is IOException or Win32Exception) { }
    }

    private void OpenDownloadsFolder()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        try { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is IOException or Win32Exception) { StatusText.Text = "Não foi possível abrir a pasta de downloads"; }
    }

    private void WhatsApp_Click(object sender, RoutedEventArgs e)
    {
        var activeTab = Tabs.SelectedItem is TabItem selected && selected.Tag is BrowserTab current ? current : null;
        CreateTab(
            "https://web.whatsapp.com/",
            "WhatsApp",
            select: true,
            profile: activeTab?.Profile ?? _activeBrowserProfile,
            runtime: activeTab?.ProfileRuntime ?? _profileRuntime);
        StatusText.Text = "WhatsApp Web aberto em uma nova aba do perfil atual";
    }

    private void SidebarToggle_Click(object sender, RoutedEventArgs e) => SetSidebarCollapsed(!_sidebarCollapsed);

    private void SetSidebarCollapsed(bool collapsed)
    {
        _sidebarCollapsed = collapsed;
        var width = new GridLength(collapsed ? 64 : 212);
        TitleSidebarColumn.Width = width;
        SidebarColumn.Width = width;
        FooterSidebarColumn.Width = width;
        SidebarLayout.Margin = collapsed ? new Thickness(4, 13, 4, 10) : new Thickness(11, 13, 11, 10);
        UpdatesCard.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        FooterBrandLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        AppBrandStackPanel.Margin = collapsed ? new Thickness(4, 0, 0, 0) : new Thickness(15, 0, 0, 0);
        if (AppBrandStackPanel.Children.OfType<Image>().FirstOrDefault() is { } appIcon)
            appIcon.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 9, 0);
        foreach (var child in AppBrandStackPanel.Children)
            if (child is TextBlock or Border)
                ((FrameworkElement)child).Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;

        foreach (var child in SidebarNavigation.Children)
        {
            if (child is TextBlock sectionHeading)
            {
                sectionHeading.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
                continue;
            }

            if (child is Button button && button.Content is StackPanel item && item.Children.Count > 1)
                for (var index = 1; index < item.Children.Count; index++)
                    if (item.Children[index] is FrameworkElement label)
                        label.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        }

        SidebarToggleButton.Content = collapsed ? "\uE76C" : "\uE76B";
        SidebarToggleButton.ToolTip = collapsed ? "Expandir barra lateral" : "Recolher barra lateral";
        StatusText.Text = collapsed ? "Barra lateral recolhida · mais espaço para a página" : "Barra lateral expandida";
    }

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
        try
        {
            var target = ResolveAddress(text);
            tab.RecoveryAttempts = 0;
            _browserRecoveryAttempts = 0;
            _lastBrowserRecoveryUtc = default;
            tab.PendingAddressBarFileNavigation = Uri.TryCreate(target, UriKind.Absolute, out var targetUri) && targetUri.Scheme == Uri.UriSchemeFile
                ? targetUri.AbsoluteUri
                : null;
            tab.Url = target;
            if (tab.WebView is null)
                _ = EnsureTabLoadedAsync(tab);
            else
                tab.WebView.CoreWebView2.Navigate(target);
            RequestSave();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"Falha ao navegar pela barra de endereço: {ex}");
            StatusText.Text = "O motor estava reiniciando; tentando abrir a página novamente…";
            try
            {
                DisposeTabWebView(tab);
                _ = EnsureTabLoadedAsync(tab);
            }
            catch (Exception recoveryError) when (recoveryError is not OutOfMemoryException)
            {
                Debug.WriteLine($"Falha ao recuperar a navegação: {recoveryError}");
                ShowTabPlaceholder(tab, "Não foi possível abrir esta página. Tente recarregar a aba.", showRetry: true);
                StatusText.Text = "Não foi possível abrir a página";
            }
        }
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
        var menu = CreateNeuraMenu(SearchEngineButton);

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
        foreach (var tab in _tabs.Where(tab => tab.Profile.Id == _activeBrowserProfile.Id && tab.IsStartPage && tab.WebView is not null))
            tab.WebView!.CoreWebView2.NavigateToString(tab.IsPrivate ? CreatePrivateStartPageHtml() : CreateStartPageHtml(tab.ProfileRuntime));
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

    private string PrivateSessionsPath => Path.Combine(_dataDirectory, "PrivateSessions");

    private sealed class AdBlockProfileState
    {
        public bool Resolved { get; set; }
        public bool FallbackActive { get; set; }
        public CoreWebView2BrowserExtension? Extension { get; set; }
    }

    private sealed record ClosedTabSnapshot(string Url, string Title, BrowserProfile Profile, BrowserProfileRuntime Runtime, bool KeepActive, string? FaviconPng);

    private sealed class DownloadEntry
    {
        public required CoreWebView2DownloadOperation Operation { get; init; }
        public required string FilePath { get; init; }
        public required string Source { get; init; }
        public DateTime StartedAt { get; init; }
        public bool Paused { get; set; }
        public bool Cancelled { get; set; }
        public TextBlock? StatusText { get; set; }
        public ProgressBar? ProgressBar { get; set; }
    }

    private sealed class PrivateBrowserSession
    {
        public required string UserDataPath { get; init; }
        public CoreWebView2Environment? Environment { get; set; }
    }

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
            else if (e.Key == Key.N && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { NewPrivateTab_Click(this, new RoutedEventArgs()); e.Handled = true; }
            else if (e.Key == Key.N) { OpenNewWindow(_activeBrowserProfile); e.Handled = true; }
            else if (e.Key == Key.T && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { ReopenClosedTab(); e.Handled = true; }
            else if (e.Key == Key.T) { CreateTab(StartPageUrl, "Nova aba", select: true); e.Handled = true; }
            else if (e.Key == Key.J) { ShowDownloads(); e.Handled = true; }
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) { if (ActiveWebView is { } zoomView) zoomView.ZoomFactor = 1.0; e.Handled = true; }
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
            _fullScreen = true;
            WindowState = WindowState.Maximized;
        }
        else
        {
            _fullScreen = false;
            WindowStyle = _normalWindowStyle;
            WindowState = _normalWindowState == WindowState.Minimized ? WindowState.Normal : _normalWindowState;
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
            ApplyGamerPriority();
            StatusText.Text = "Modo gamer desativado";
        }
        RefreshStartPages();
        RequestSave();
    }

    private void RefreshStartPages()
    {
        foreach (var tab in _tabs.Where(tab => tab.IsStartPage && tab.WebView is not null))
            tab.WebView!.CoreWebView2.NavigateToString(tab.IsPrivate ? CreatePrivateStartPageHtml() : CreateStartPageHtml(tab.ProfileRuntime));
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
        var environments = _tabs.Where(tab => tab.ProfileRuntime.GamerMode)
            .Select(tab => tab.IsPrivate ? tab.PrivateEnvironment : tab.ProfileRuntime.Environment)
            .Concat(_privateSessions.Where(pair => _tabs.Any(tab => tab.IsPrivate && tab.Profile.Id == pair.Key && tab.ProfileRuntime.GamerMode)).Select(pair => pair.Value.Environment))
            .Where(environment => environment is not null)
            .Distinct()
            .ToArray();
        foreach (var environment in environments)
        {
            try
            {
                foreach (var info in environment!.GetProcessInfos())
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

    private async Task SaveSessionAsync(bool excludeThisWindow = false)
    {
        if (!_savePending && !excludeThisWindow)
            return;
        if (_tabs.Count == 0 && !Application.Current.Windows.OfType<MainWindow>().Any(window => window != this && window._ready))
            return;

        try
        {
            var windows = Application.Current.Windows.OfType<MainWindow>()
                .Where(window => window._ready && (!excludeThisWindow || window != this))
                .ToList();
            if (!excludeThisWindow && _ready && !windows.Contains(this))
                windows.Add(this);

            var openTabs = windows.SelectMany(window => window._tabs).ToList();
            foreach (var profileTabs in openTabs.Where(tab => !tab.IsPrivate).GroupBy(tab => tab.Profile.Id, StringComparer.OrdinalIgnoreCase))
            {
                var profileTabList = profileTabs.ToList();
                var runtime = profileTabList[0].ProfileRuntime;
                var savedTabs = profileTabList.Select(tab => new SavedTab
                {
                    Url = tab.IsStartPage || tab.IsExtensionPage ? "" : tab.Url,
                    Title = tab.IsExtensionPage ? "Nova aba" : tab.Title,
                    FaviconPng = IsWebAddress(tab.Url) ? tab.PageIcon.SavedPngFor(tab.Url) : null,
                    KeepActive = tab.KeepActive
                }).ToList();
                var selectedTab = windows.Select(window => (window.Tabs.SelectedItem as TabItem)?.Tag as BrowserTab)
                    .FirstOrDefault(tab => tab is not null && tab.Profile.Id.Equals(profileTabs.Key, StringComparison.OrdinalIgnoreCase));
                var activeIndex = selectedTab is null ? 0 : profileTabList.IndexOf(selectedTab);
                if (activeIndex < 0)
                    activeIndex = 0;

                var session = new SessionData
                {
                    ActiveTabIndex = activeIndex,
                    GamerMode = runtime.GamerMode,
                    AdBlockEnabled = runtime.AdBlockEnabled,
                    AdBlockAllowedSites = runtime.AdBlockAllowedSites.Order(StringComparer.OrdinalIgnoreCase).ToList(),
                    PasswordAutosaveEnabled = runtime.PasswordAutosaveEnabled,
                    ShareGoogleSession = runtime.ShareGoogleSession,
                    ShowFavoritesBar = runtime.ShowFavoritesBar,
                    SearchEngine = runtime.SearchEngine,
                    Favorites = runtime.Favorites.ToList(),
                    FavoriteFolders = runtime.FavoriteFolders.ToList(),
                    SiteZoomFactors = new Dictionary<string, double>(runtime.SiteZoomFactors, StringComparer.OrdinalIgnoreCase),
                    DeletedFavorites = runtime.DeletedFavorites.ToList(),
                    History = runtime.History.ToList(),
                    Tabs = savedTabs
                };
                await runtime.SaveLock.WaitAsync();
                try { await SessionStore.SaveAsync(GetProfileSessionPath(runtime.ProfileId), session); }
                finally { runtime.SaveLock.Release(); }
            }
            _savePending = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            StatusText.Text = $"Não foi possível salvar a sessão: {ex.Message}";
        }
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closeAfterSave)
        {
            if (HasOtherWindowForAnyProfile())
            {
                _savePending = true;
                await SaveSessionAsync(excludeThisWindow: true);
            }
            RestorePriorities();
            foreach (var tab in _tabs)
                DisposeTabWebView(tab);
            await DisposeAdBlockBridgeAsync();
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
        await DisposeAdBlockBridgeAsync();
        await EndPrivateSessionAsync(closeWindow: true);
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

    private static string CreatePrivateStartPageHtml() => """
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Guia anônima</title>
        <style>
        :root{color-scheme:dark}*{box-sizing:border-box}body{margin:0;min-height:100vh;display:grid;place-items:center;background:radial-gradient(ellipse at 50% 38%,#10243a,#080f19 68%);color:#eaf3fc;font:15px Segoe UI,Arial,sans-serif}.card{max-width:650px;padding:48px;text-align:center;border:1px solid #23415c;border-radius:22px;background:#0a1725d9;box-shadow:0 24px 80px #0008}.icon{margin:auto auto 24px;width:64px;height:64px;display:grid;place-items:center;border-radius:50%;background:#132d47;color:#70ceff;font-size:30px}h1{font-size:28px;margin:0 0 14px}p{color:#aabbd0;line-height:1.7;margin:8px 0}.note{margin-top:24px;padding:13px 16px;border-radius:12px;background:#102238;color:#86b8e0;font-size:13px}
        </style></head><body><main class="card"><div class="icon">◉</div><h1>Você está em uma guia anônima</h1><p>O Neura Play não guarda o histórico, cookies, cache ou dados dos sites desta sessão depois que todas as guias anônimas forem fechadas.</p><div class="note">Sites, provedores de internet e redes da sua escola ou trabalho ainda podem ver sua atividade. A guia anônima não é uma VPN.</div></main></body></html>
        """;

    private string CreateStartPageHtml(BrowserProfileRuntime? runtime = null)
    {
        runtime ??= _profileRuntime;
        var searchEngine = runtime?.SearchEngine ?? _searchEngine;
        var gamerMode = runtime?.GamerMode ?? _gamerMode;
        var tabCount = runtime is null ? _tabs.Count : _tabs.Count(tab => tab.Profile.Id == runtime.ProfileId);
        var searchEndpoint = searchEngine switch
        {
            "Bing" => "https://www.bing.com/search?q=",
            "DuckDuckGo" => "https://duckduckgo.com/?q=",
            _ => "https://www.google.com/search?q="
        };
        return StartPageTemplate.Replace("{{searchEndpoint}}", searchEndpoint, StringComparison.Ordinal)
            .Replace("{{searchEngine}}", searchEngine.ToUpperInvariant(), StringComparison.Ordinal)
            .Replace("{{tabCount}}", tabCount.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{gamerState}}", gamerMode ? "ATIVO" : "DESATIVADO", StringComparison.Ordinal)
            .Replace("{{gamerDescription}}", gamerMode ? "WebView2 em prioridade acima do normal." : "Eleva a prioridade do WebView2; FPS não garantido.", StringComparison.Ordinal);
    }

    private string CreateHistoryPageHtml(BrowserProfileRuntime? runtime = null)
    {
        var history = runtime?.History ?? _history;
        var clearButton = "<button class=clear type=button onclick=\"chrome.webview.postMessage('clear-history')\">Apagar histórico</button>";
        var html = new System.Text.StringBuilder(CreateListPageStart("Histórico", "Páginas visitadas neste perfil", history.Count, clearButton));
        if (history.Count == 0)
            html.Append("<div class=empty>Seu histórico aparecerá aqui conforme você navega.</div>");
        else
            foreach (var entry in history)
                html.Append(BuildListEntry(entry.Title, entry.Url, entry.VisitedAt));
        html.Append("</section></main></body></html>");
        return html.ToString();
    }

    private string CreateFavoritesPageHtml(BrowserProfileRuntime? runtime = null)
    {
        var favorites = runtime?.Favorites ?? _favorites;
        var html = new System.Text.StringBuilder(CreateListPageStart("Favoritos", "Suas páginas salvas neste perfil", favorites.Count));
        if (favorites.Count == 0)
            html.Append("<div class=empty>Abra uma página e use a estrela ao lado do endereço para salvá-la.</div>");
        else
            foreach (var entry in favorites.OrderByDescending(item => item.AddedAt))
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
        .stats{display:grid;grid-template-columns:repeat(3,1fr);gap:13px;margin-top:14px}.stat{min-height:84px;background:linear-gradient(145deg,#0c1a29,#091522);border:1px solid #203c57;border-radius:12px;padding:15px 18px;box-shadow:0 9px 24px #0002;transition:transform .18s,border-color .18s,background .18s;animation:rise-in .4s cubic-bezier(.2,.75,.25,1) both}.stat:nth-child(2){animation-delay:35ms}.stat:nth-child(3){animation-delay:70ms}.stat:hover{transform:translateY(-2px);border-color:#35648a;background:linear-gradient(145deg,#0d2032,#091522)}.stat small{display:block;color:#91a5b9;font-size:10px;letter-spacing:.04em}.stat b{display:block;color:#ecf5fc;font-size:18px;margin-top:8px}.stat b em{font-style:normal;color:#71cfff}.stat span{display:block;color:#8196aa;font-size:9px;margin-top:3px}.quick{margin-top:23px;animation:rise-in .45s .08s cubic-bezier(.2,.75,.25,1) both}.quickhead{display:flex;justify-content:space-between;align-items:center;margin-bottom:11px}.quickhead h2{font-size:15px;margin:0;letter-spacing:-.01em}.quickhead span{font-size:10px;color:#8499ad}.games{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px}.game{display:flex;align-items:center;gap:12px;text-decoration:none;color:#e7f0f8;padding:14px;border:1px solid #203c57;background:linear-gradient(145deg,#0d1c2c,#091522);border-radius:11px;box-shadow:0 6px 18px #0002;transition:transform .18s,border-color .18s,background .18s,box-shadow .18s}.game:hover{transform:translateY(-2px);border-color:#4384b5;background:linear-gradient(145deg,#11253a,#0b1928);box-shadow:0 12px 25px #0004}button.game{font:inherit;text-align:left;width:100%;cursor:pointer}.gameicon{width:36px;height:36px;flex:0 0 36px;display:grid;place-items:center;border-radius:10px;color:#07111c;font-weight:800;font-size:12px;background:linear-gradient(135deg,#8bdcff,#4a92f5);box-shadow:inset 0 1px #ffffff80}.game:nth-child(2) .gameicon{background:linear-gradient(135deg,#ffc77c,#f08084)}.game:nth-child(3) .gameicon{background:linear-gradient(135deg,#d2b4ff,#819eff)}.game:nth-child(4) .gameicon{background:linear-gradient(135deg,#f4e985,#83ddb4)}.game:nth-child(5) .gameicon{background:linear-gradient(135deg,#8ce8cf,#42b9a8)}.gamecopy b{display:block;font-size:11px;font-weight:700}.gamecopy small{display:block;color:#91a5b9;font-size:9px;margin-top:3px}.foot{color:#70869b;font-size:9px;margin:22px 2px 0;letter-spacing:.035em}.foot strong{color:#7dbfe9;font-weight:600}@keyframes rise-in{from{opacity:0;transform:translateY(7px)}to{opacity:1;transform:translateY(0)}}
        @media(max-width:760px){main{width:calc(100% - 28px);padding-top:17px}.hero{grid-template-columns:1fr}.welcome{padding:23px}.promo{border-left:0;border-top:1px solid #23415f}.games{grid-template-columns:repeat(2,minmax(0,1fr))}.stats{gap:8px}.stat{padding:12px}.stat b{font-size:15px}}
        @media(max-width:480px){.stats{grid-template-columns:1fr}.stat{min-height:70px}.quickhead span{display:none}.search button{padding:0 10px}.foot{line-height:1.7}}
        @media(prefers-reduced-motion:reduce){*,*::before,*::after{animation-duration:.01ms!important;animation-iteration-count:1!important;scroll-behavior:auto!important;transition-duration:.01ms!important}}
        </style></head><body><main>
        <section class="hero"><div class="welcome"><div class="eyebrow">Painel de navegação</div><h1 class="title">Neura <span>Play</span></h1><div class="statusline"><div class="statusring">N</div><div class="statuscopy"><b>Pronto para navegar</b><small>Abas e jogos em um só lugar.</small></div></div>
        <form class="search" action="{{searchEndpoint}}" method="get"><input name="q" autofocus placeholder="Pesquisar na web ou digitar endereço" aria-label="Pesquisar"><button type="submit">Pesquisar&nbsp; ↗</button></form><div class="searchnote">BUSCAR COM <b>{{searchEngine}}</b> · ALTERE EM CONFIGURAÇÕES</div></div>
        <aside class="promo"><svg class="promoicon" viewBox="0 0 256 256" aria-hidden="true"><defs><linearGradient id="neura" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#8ad7ff"/><stop offset=".55" stop-color="#348cf5"/><stop offset="1" stop-color="#2f62ec"/></linearGradient></defs><path d="M54 190V66h37l74 88V66h37v124h-36L91 102v88z" fill="url(#neura)"/></svg><div class="eyebrow">Neura gaming</div><h2>Jogue direto no navegador.</h2><p>Abra jogos web com suporte a HTML5, WebGL e WebAssembly pelo motor Edge WebView2.</p><a class="primary" href="https://www.crazygames.com" target="_blank">EXPLORAR JOGOS&nbsp; ↗</a></aside></section>
        <section class="stats"><div class="stat"><small>ABAS ABERTAS</small><b>{{tabCount}}</b><span>Sem limite artificial de abas</span></div><div class="stat"><small>MECANISMO DE BUSCA</small><b><em>{{searchEngine}}</em></b><span>Você escolhe no menu lateral</span></div><div class="stat"><small>MODO GAMER</small><b><em>{{gamerState}}</em></b><span>{{gamerDescription}}</span></div></section>
        <section class="quick"><div class="quickhead"><h2>Acesso rápido</h2><span>Jogos e ferramentas</span></div><div class="games"><a class="game" href="https://www.roblox.com" target="_blank"><span class="gameicon">R</span><span class="gamecopy"><b>Roblox</b><small>Experiências e jogos</small></span></a><a class="game" href="https://www.crazygames.com" target="_blank"><span class="gameicon">CG</span><span class="gamecopy"><b>CrazyGames</b><small>Jogos no navegador</small></span></a><a class="game" href="https://poki.com" target="_blank"><span class="gameicon">P</span><span class="gamecopy"><b>Poki</b><small>Jogue sem instalar</small></span></a><a class="game" href="https://itch.io/games" target="_blank"><span class="gameicon">i</span><span class="gamecopy"><b>itch.io</b><small>Jogos independentes</small></span></a><button class="game" type="button" aria-label="Abrir a extensão Urban VPN" onclick="chrome.webview.postMessage('open-urban-vpn')"><span class="gameicon">VPN</span><span class="gamecopy"><b>Urban VPN</b><small>Abrir extensão</small></span></button></div></section>
        <div class="foot">SUA SESSÃO É SALVA NESTE COMPUTADOR <strong>·</strong> CTRL+T NOVA ABA <strong>·</strong> CTRL+L PESQUISA</div></main></body></html>
        """;
}

