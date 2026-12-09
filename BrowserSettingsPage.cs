using Microsoft.Web.WebView2.Core;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ultra_browser;

public partial class MainWindow
{
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is not TabItem selected || selected.Tag is not BrowserTab tab)
            return;

        if (tab.IsPrivate)
        {
            StatusText.Text = "Abra Configurações em uma aba normal para acessar o cofre e os dados do perfil";
            return;
        }

        if (!tab.IsSettingsPage)
        {
            tab.SettingsReturnUrl = tab.Url;
            tab.SettingsMessageToken = Guid.NewGuid().ToString("N");
        }
        else if (string.IsNullOrWhiteSpace(tab.SettingsMessageToken))
            tab.SettingsMessageToken = Guid.NewGuid().ToString("N");

        tab.Url = SettingsPageUrl;
        tab.LastInternalUrl = SettingsPageUrl;
        tab.Title = "Configurações";
        tab.TitleBlock.Text = tab.Title;
        tab.Item.ToolTip = tab.Title;
        Title = "Configurações — Neura Play";
        CaptionTitle.Text = "Configurações";
        UpdateAddressBar(tab);
        UpdateFavoriteButton(tab);

        if (tab.WebView is null)
            _ = EnsureTabLoadedAsync(tab);
        else
            tab.WebView.CoreWebView2.NavigateToString(CreateSettingsPageHtml(tab));

        RequestSave();
    }

    private string CreateSettingsPageHtml(BrowserTab tab)
    {
        var runtime = tab.ProfileRuntime;
        var profileName = WebUtility.HtmlEncode(tab.Profile.Name);
        var searchEngine = WebUtility.HtmlEncode(runtime.SearchEngine);
        var updateStatus = WebUtility.HtmlEncode(UpdateStatusLabel?.Text ?? "Verificação automática ao iniciar");
        var messageToken = tab.SettingsMessageToken ??= Guid.NewGuid().ToString("N");
        var passwordState = runtime.PasswordAutosaveEnabled ? "Ligado" : "Desligado";
        var googleSessionState = runtime.ShareGoogleSession ? "Ligado" : "Desligado";
        var gamerState = runtime.GamerMode ? "Ligado" : "Desligado";
        var adBlockState = runtime.AdBlockEnabled ? "Ligado" : "Desligado";
        var passwordAction = runtime.PasswordAutosaveEnabled ? "Desativar" : "Ativar";
        var gamerAction = runtime.GamerMode ? "Desativar" : "Ativar";
        var adBlockAction = runtime.AdBlockEnabled ? "Desativar" : "Ativar";
        var host = AdBlockRules.GetHostname(tab.SettingsReturnUrl);
        var siteCard = "";
        if (host is not null)
        {
            var allowed = AdBlockRules.FindAllowedSite(tab.SettingsReturnUrl, runtime.AdBlockAllowedSites) is not null;
            siteCard = $$"""
                <section class="card"><div class="cardhead"><span class="icon">◉</span><div><h2>Anúncios neste site</h2><p>{{WebUtility.HtmlEncode(host)}}</p></div><span class="pill {{(allowed ? "off" : "on")}}">{{(allowed ? "Permitidos" : "Bloqueados")}}</span></div><button class="action" onclick="act('settings:site-ads')">{{(allowed ? "Reativar bloqueio" : "Permitir anúncios")}}</button></section>
                """;
        }

        var backButton = tab.SettingsReturnUrl is not null && !tab.IsSettingsPage
            ? "<button class=back onclick=\"act('settings:back')\">← Voltar para a página</button>"
            : "";

        return $$$"""
            <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Configurações</title>
            <style>
            *{box-sizing:border-box} :root{color-scheme:dark} body{margin:0;min-height:100vh;background:radial-gradient(ellipse at 78% 0,#133156 0,transparent 38%),#060d17;color:#edf4fc;font:14px "Segoe UI",Arial,sans-serif} main{width:min(1040px,calc(100% - 48px));margin:auto;padding:34px 0 48px}.top{display:flex;justify-content:space-between;align-items:flex-end;gap:18px;margin-bottom:22px;padding-bottom:17px;border-bottom:1px solid #1c3650}.eyebrow{color:#70ceff;font-size:10px;font-weight:750;letter-spacing:.16em;text-transform:uppercase}h1{margin:7px 0 5px;font-size:32px;letter-spacing:-.035em} .subtitle{margin:0;color:#9aafc3;font-size:12px}.back{border:1px solid #284763;border-radius:8px;background:#0b1b2b;color:#cde5f8;padding:8px 11px;cursor:pointer}.back:hover,.action:hover{background:#15324b;border-color:#4c94c7}.grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:14px}.card{border:1px solid #203c57;border-radius:13px;background:linear-gradient(145deg,#0d1b2a,#091522);padding:17px;box-shadow:0 10px 26px #0003;min-width:0}.cardhead{display:flex;align-items:center;gap:11px;margin-bottom:14px}.icon{width:34px;height:34px;flex:0 0 34px;display:grid;place-items:center;border-radius:10px;background:#102d48;color:#75ceff;font-size:17px}.card h2{font-size:14px;margin:0 0 3px}.card p{font-size:10px;line-height:1.55;color:#91a7bc;margin:0}.pill{margin-left:auto;border:1px solid #285640;border-radius:20px;background:#0d2b24;color:#82e0b4;padding:5px 9px;font-size:9px;font-weight:700;white-space:nowrap}.pill.off{border-color:#3b4653;background:#18212a;color:#a9b6c4}.action{width:100%;min-height:36px;border:1px solid #294968;border-radius:8px;background:#0d2235;color:#e2f1ff;font:600 11px "Segoe UI",Arial,sans-serif;padding:8px 10px;text-align:left;cursor:pointer;transition:background .15s,border-color .15s,transform .15s}.action:hover{transform:translateY(-1px)}.stack{display:grid;gap:8px}.note{margin-top:12px;color:#7f96ac;font-size:10px;line-height:1.6}.update{color:#a9c9e2;font-size:11px;margin:0 0 10px}.footer{margin:17px 2px 0;color:#71879d;font-size:10px;line-height:1.6}.footer b{color:#95cbea;font-weight:600}
            @media(max-width:700px){main{width:calc(100% - 28px);padding-top:22px}.grid{grid-template-columns:1fr}.top{align-items:flex-start;flex-direction:column}h1{font-size:28px}}
            @media(prefers-reduced-motion:reduce){*,*::before,*::after{transition-duration:.01ms!important;scroll-behavior:auto!important}}
            </style></head><body><main><header class="top"><div><div class="eyebrow">Neura Play · {{{profileName}}}</div><h1>Configurações</h1><p class="subtitle">Ajuste os recursos do seu perfil em um só lugar.</p></div>{{{backButton}}}</header>
            <div class="grid">
              <section class="card"><div class="cardhead"><span class="icon">⚡</span><div><h2>Experiência</h2><p>Preferências para navegação e jogos.</p></div></div><div class="stack"><button class="action" onclick="act('settings:gamer')">Modo gamer · <b>{{{gamerState}}}</b>　—　{{{gamerAction}}}</button><button class="action" onclick="act('settings:search')">Mecanismo de busca · <b>{{{searchEngine}}}</b>　—　alterar</button></div><p class="note">O modo gamer eleva a prioridade dos processos do WebView2; não libera RAM nem garante mais FPS.</p></section>
              <section class="card"><div class="cardhead"><span class="icon">⛨</span><div><h2>Privacidade</h2><p>Bloqueio de anúncios e exceções por site.</p></div><span class="pill {{{(runtime.AdBlockEnabled ? "on" : "off")}}}">{{{adBlockState}}}</span></div><button class="action" onclick="act('settings:ads')">{{{adBlockAction}}} bloqueador de anúncios</button><p class="note">Listas de filtro bloqueiam muitos anúncios, mas alguns anúncios integrados ao site e vídeos de recompensa podem passar ou ser afetados.</p></section>
              {{{siteCard}}}
              <section class="card"><div class="cardhead"><span class="icon">🔐</span><div><h2>Senhas e cofre</h2><p>Dados separados por perfil e armazenados neste PC.</p></div><span class="pill {{{(runtime.PasswordAutosaveEnabled ? "on" : "off")}}}">{{{passwordState}}}</span></div><div class="stack"><button class="action" onclick="act('settings:passwords')">{{{passwordAction}}} pergunta para salvar senhas</button><button class="action" onclick="act('settings:vault')">Abrir Cofre Neura</button><button class="action" onclick="act('settings:import')">Importar senhas do Chrome (CSV)</button></div><p class="note">O cofre é protegido pela sua senha mestra. O salvamento do WebView2 fica neste PC e não sincroniza com o Google.</p></section>
              <section class="card"><div class="cardhead"><span class="icon">G</span><div><h2>Conta Google entre perfis</h2><p>Usa os dados Google do perfil Padrão.</p></div><span class="pill {{{(runtime.ShareGoogleSession ? "on" : "off")}}}">{{{googleSessionState}}}</span></div><button class="action" onclick="act('settings:google-session')">{{{(runtime.ShareGoogleSession ? "Desativar" : "Ativar")}}} compartilhamento neste perfil</button><p class="note">Com a opção ativa, páginas Google neste perfil usam o armazenamento Google do perfil Padrão, incluindo contas e sessões. Outros sites continuam com os dados próprios deste perfil. Senhas e preenchimento automático nativos ficam desligados nas páginas Google compartilhadas; o Cofre Neura continua separado. Pop-ups de login iniciados por outros sites podem continuar isolados.</p></section>
              <section class="card"><div class="cardhead"><span class="icon">▣</span><div><h2>Sessão e backup</h2><p>Salve abas e faça uma cópia criptografada.</p></div></div><div class="stack"><button class="action" onclick="act('settings:session')">Salvar sessão agora</button><button class="action" onclick="act('settings:export')">Exportar backup criptografado</button><button class="action" onclick="act('settings:restore')">Restaurar backup</button></div><p class="note">A sessão também é salva automaticamente. O backup do cofre não inclui cookies nem sessões de sites.</p></section>
              <section class="card"><div class="cardhead"><span class="icon">🧩</span><div><h2>Extensões</h2><p>Instaladas no perfil {{{profileName}}}.</p></div></div><button class="action" onclick="act('settings:extensions')">Abrir gerenciador de extensões</button><p class="note">Extensões compatíveis executam automaticamente quando ativadas. O suporte a janelas de ação depende do WebView2 e pode variar.</p></section>
              <section class="card"><div class="cardhead"><span class="icon">↻</span><div><h2>Atualizações</h2><p>O Neura verifica atualizações ao iniciar.</p></div></div><p class="update">{{{updateStatus}}}</p><button class="action" onclick="act('settings:updates')">Verificar agora</button></section>
              <section class="card"><div class="cardhead"><span class="icon">🌐</span><div><h2>Navegador padrão</h2><p>Escolha o Neura Play para abrir links.</p></div></div><button class="action" onclick="act('settings:default-browser')">Definir como padrão</button><p class="note">O Windows abrirá as Configurações para você confirmar a escolha. O Neura não altera o padrão sem sua autorização.</p></section>
              <section class="card"><div class="cardhead"><span class="icon">ⓘ</span><div><h2>Sobre o Neura Play</h2><p>Motor de navegação Microsoft Edge WebView2.</p></div></div><button class="action" onclick="act('settings:about')">Ver versão e informações</button></section>
            </div><p class="footer"><b>Dica:</b> use o botão de peça de quebra-cabeça ao lado do endereço para abrir o gerenciador de extensões a qualquer momento.</p></main>
            <script>const token='{{{messageToken}}}';function act(command){try{window.chrome.webview.postMessage(JSON.stringify({token,command}))}catch{}}</script></body></html>
            """;
    }

    private async Task HandleSettingsPageMessageAsync(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (tab.IsPrivate || !tab.IsSettingsPage || !ReferenceEquals(Tabs.SelectedItem, tab.Item) || tab.WebView is null)
            return;

        // The settings UI is generated by the app with NavigateToString. Never accept
        // commands from a web origin, even if navigation is in progress.
        if (Uri.TryCreate(args.Source, UriKind.Absolute, out var source) && source.Scheme is "http" or "https")
            return;

        string command;
        try
        {
            using var message = JsonDocument.Parse(args.TryGetWebMessageAsString());
            var root = message.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("token", out var token) || token.GetString() != tab.SettingsMessageToken ||
                !root.TryGetProperty("command", out var action) || action.ValueKind != JsonValueKind.String)
                return;
            command = action.GetString() ?? "";
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException)
        {
            return;
        }
        if (command.Length > 64)
            return;

        try
        {
            switch (command)
            {
                case "settings:gamer":
                    SetGamerMode(!tab.ProfileRuntime.GamerMode);
                    break;
                case "settings:ads":
                    await ToggleAdBlockAsync();
                    break;
                case "settings:site-ads":
                    await ToggleSiteAdBlockForTabAsync(tab, tab.SettingsReturnUrl);
                    break;
                case "settings:passwords":
                    PasswordAutosave_Click(this, new RoutedEventArgs());
                    break;
                case "settings:google-session":
                    await ToggleGoogleSessionSharingAsync(tab);
                    break;
                case "settings:vault":
                    if (await EnsureVaultUnlockedAsync())
                        ShowVaultWindow();
                    break;
                case "settings:import":
                    await ImportChromeCsvAsync(this);
                    break;
                case "settings:export":
                    await ExportVaultBackupAsync(this);
                    break;
                case "settings:restore":
                    await RestoreVaultBackupAsync(this);
                    break;
                case "settings:session":
                    _savePending = true;
                    await SaveSessionAsync();
                    StatusText.Text = "Sessão salva";
                    break;
                case "settings:extensions":
                    await OpenExtensionsManagerAsync(tab);
                    break;
                case "settings:updates":
                    await CheckForUpdatesAsync(force: true);
                    break;
                case "settings:default-browser":
                    DefaultBrowserRegistration.RegisterAndOpenSettings();
                    StatusText.Text = "Confirme o Neura Play nas Configurações do Windows";
                    break;
                case "settings:about":
                    About_Click(this, new RoutedEventArgs());
                    break;
                case "settings:search":
                    var engines = new[] { "Google", "Bing", "DuckDuckGo" };
                    var current = Array.IndexOf(engines, tab.ProfileRuntime.SearchEngine);
                    SetSearchEngine(engines[(current + 1 + engines.Length) % engines.Length]);
                    break;
                case "settings:back":
                    ReturnFromSettings(tab);
                    break;
                default:
                    return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText.Text = $"Não foi possível aplicar a configuração: {ex.Message}";
        }

        if (!tab.IsClosed && tab.IsSettingsPage && tab.WebView?.CoreWebView2 is { } core)
        {
            tab.LastInternalUrl = SettingsPageUrl;
            core.NavigateToString(CreateSettingsPageHtml(tab));
        }
    }

    private async Task ToggleGoogleSessionSharingAsync(BrowserTab settingsTab)
    {
        var runtime = settingsTab.ProfileRuntime;
        if (!runtime.ShareGoogleSession)
        {
            var consent = MessageBox.Show(this,
                "Ativar o compartilhamento Google neste perfil? Páginas Google usarão as contas, cookies e dados locais Google do perfil Padrão. Os dados de outros sites continuarão separados por perfil. Senhas e preenchimento automático nativos ficam desligados nas páginas Google compartilhadas; o Cofre Neura segue separado. Pop-ups Google abertos por outros sites podem continuar isolados.",
                "Compartilhar sessão Google", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (consent != MessageBoxResult.Yes)
                return;
            runtime.ShareGoogleSession = true;
        }
        else
            runtime.ShareGoogleSession = false;

        RequestSave();
        StatusText.Text = runtime.ShareGoogleSession
            ? "Compartilhamento Google ativado; abrindo as páginas Google pelo perfil Padrão"
            : "Compartilhamento Google desativado neste perfil";
        await ReconcileGoogleProfileRoutesAsync(runtime.ProfileId);
    }

    private void ReturnFromSettings(BrowserTab tab)
    {
        switch (tab.SettingsReturnUrl)
        {
            case StartPageUrl:
                Home_Click(this, new RoutedEventArgs());
                break;
            case HistoryPageUrl:
                History_Click(this, new RoutedEventArgs());
                break;
            case FavoritesPageUrl:
                Favorites_Click(this, new RoutedEventArgs());
                break;
            case { } address when IsWebAddress(address):
                NavigateAddress(address);
                break;
        }
    }
}
