using System.Windows;
using System.Windows.Controls;

namespace ultra_browser;

public partial class MainWindow
{
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is not TabItem)
            return;

        OpenInternalPage(HelpPageUrl, "Ajuda", CreateHelpPageHtml());
    }

    private static string CreateHelpPageHtml() => """
        <!doctype html>
        <html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Ajuda — Neura Play</title><style>
        *{box-sizing:border-box}body{margin:0;background:radial-gradient(ellipse at 82% 0,#153253 0,transparent 38%),#050b13;color:#edf4fc;font:14px "Segoe UI",Arial,sans-serif;min-height:100vh}
        main{width:min(1080px,calc(100% - 44px));margin:0 auto;padding:34px 0 48px}.eyebrow{color:#69c9ff;text-transform:uppercase;font-size:10px;font-weight:700;letter-spacing:.16em}
        h1{font-size:36px;letter-spacing:-.035em;margin:8px 0}.intro{color:#a8bbce;line-height:1.6;max-width:720px;margin:0 0 22px}.section-title{font-size:17px;margin:27px 0 12px;letter-spacing:-.02em}
        .grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:11px}.card{background:linear-gradient(145deg,#0d1c2c,#091522);border:1px solid #203c57;border-radius:12px;padding:16px;box-shadow:0 8px 20px #0002;transition:transform .16s,border-color .16s}.card:hover{transform:translateY(-1px);border-color:#3d759f}
        .card h3{font-size:13px;margin:0 0 8px;color:#f0f6fc}.card p,.card li{font-size:11px;line-height:1.65;color:#a3b6c9}.card p{margin:0}.card ul{padding-left:18px;margin:8px 0 0}.accent{color:#71cfff;font-weight:650}.kbd{display:inline-block;padding:2px 6px;margin:1px;border:1px solid #34516b;border-bottom-width:2px;border-radius:5px;background:#0b1a29;color:#dceeff;font:10px Consolas,monospace;white-space:nowrap}
        .shortcuts{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px}.shortcut{display:flex;justify-content:space-between;align-items:center;gap:10px;padding:9px 11px;background:#0a1826;border:1px solid #1d3852;border-radius:8px}.shortcut>span:first-child{font-size:11px;color:#b3c5d7}.keys{display:flex;align-items:center;gap:3px}.note{margin-top:15px;padding:12px 14px;border-left:3px solid #3899e6;background:#0b1c2b;border-radius:0 8px 8px 0;color:#9fb4c8;font-size:11px;line-height:1.6}.foot{margin-top:24px;color:#7289a0;font-size:10px;line-height:1.7}
        @media(max-width:700px){main{width:calc(100% - 28px);padding-top:23px}.grid,.shortcuts{grid-template-columns:1fr}h1{font-size:30px}}
        @media(prefers-reduced-motion:reduce){*,*::before,*::after{animation-duration:.01ms!important;transition-duration:.01ms!important}}
        </style></head><body><main>
        <div class="eyebrow">Central de ajuda · Neura Play</div><h1>Como usar o navegador</h1>
        <p class="intro">Um guia rápido das ferramentas, dos perfis e dos atalhos. As opções de configuração ficam em <b>Configurações</b>; os controles mais usados aparecem na barra lateral e ao lado do endereço.</p>
        <h2 class="section-title">Abas, janelas e perfis</h2><section class="grid">
          <article class="card"><h3>Organizar e separar abas</h3><p>Arraste uma aba para outra posição para reorganizar. Arraste-a para fora da faixa de abas para abrir uma janela separada. As setas ao lado do seletor de perfil percorrem as abas que não cabem na tela.</p></article>
          <article class="card"><h3>Perfis</h3><p>Use o nome do perfil no alto da janela para escolher ou criar um perfil. A etiqueta colorida em cada aba mostra a qual perfil ela pertence. O botão de janela permite abrir outra janela com o perfil escolhido.</p></article>
          <article class="card"><h3>Guia anônima</h3><p>Use <span class="kbd">Ctrl</span> + <span class="kbd">Shift</span> + <span class="kbd">N</span> para abrir uma guia privada. Ela não grava histórico nem usa o cofre do perfil; os dados temporários são descartados quando as guias privadas são fechadas.</p></article>
          <article class="card"><h3>Barra lateral compacta</h3><p>Clique na seta no canto superior esquerdo para recolher a barra lateral e ampliar a página. Clique de novo para exibir os nomes e controles.</p></article>
        </section>
        <h2 class="section-title">Ferramentas</h2><section class="grid">
          <article class="card"><h3>Extensões</h3><p>Abra <span class="accent">Extensões</span> na lateral. Instale uma extensão carregando a pasta descompactada ou acesse a Chrome Web Store. No gerenciador, use <b>Abrir em guia</b> para ver a interface de extensões como a MetaMask; ative, desative ou remova cada uma ali.</p><div class="note">O Neura usa o motor Microsoft Edge WebView2. Muitas extensões Chromium funcionam, mas recursos específicos do Chrome, como certos painéis laterais e APIs, podem não estar disponíveis.</div></article>
          <article class="card"><h3>Bloqueador de anúncios</h3><p>O escudo ao lado do endereço permite ativar ou desativar o bloqueio no site atual. As regras gerais ficam em <span class="accent">Configurações</span>. Alguns anúncios incorporados e anúncios do YouTube podem continuar aparecendo.</p></article>
          <article class="card"><h3>Modo gamer</h3><p>Ative ou configure em <span class="accent">Configurações</span>. Ele coloca os processos do WebView2 em prioridade acima do normal no Windows. Isso não libera memória nem garante mais FPS; em carga alta pode deixar outros programas menos responsivos.</p></article>
          <article class="card"><h3>Downloads</h3><p>Abra <span class="accent">Downloads</span> na lateral ou use <span class="kbd">Ctrl</span> + <span class="kbd">J</span>. Acompanhe o progresso, pause, retome ou cancele. Ao terminar, use <b>Abrir arquivo</b> ou <b>Abrir pasta</b>.</p></article>
          <article class="card"><h3>Favoritos e pastas</h3><p>Use a estrela ou <span class="kbd">Ctrl</span> + <span class="kbd">D</span> para salvar a página. Na barra de favoritos, abra <b>Pastas</b> para filtrar ou criar uma pasta. Clique com o botão direito em um favorito para movê-lo.</p></article>
          <article class="card"><h3>Histórico</h3><p>Use <span class="kbd">Ctrl</span> + <span class="kbd">H</span> para consultar e apagar o histórico do perfil atual. Guias anônimas não aparecem nele.</p></article>
          <article class="card"><h3>Zoom por site</h3><p>Use <span class="kbd">Ctrl</span> + <span class="kbd">+</span> ou <span class="kbd">Ctrl</span> + <span class="kbd">−</span> para ajustar a página. <span class="kbd">Ctrl</span> + <span class="kbd">0</span> volta a 100%. O Neura guarda o zoom por site e perfil.</p></article>
          <article class="card"><h3>WhatsApp Web</h3><p>Abra <span class="accent">WhatsApp</span> na lateral. O Neura cria uma aba no perfil atual; entre com o QR Code para usar sua sessão nesse perfil.</p></article>
          <article class="card"><h3>Cofre e senhas</h3><p>Em <span class="accent">Configurações</span>, abra o Cofre Neura para ver ou importar senhas. O cofre é local e separado por perfil. O backup criptografado pode ser exportado para um arquivo e enviado manualmente para outro computador; não há sincronização automática na nuvem.</p></article>
          <article class="card"><h3>Atualizações</h3><p>O Neura verifica atualizações ao iniciar. Use <b>Verificar agora</b> na parte inferior da lateral para consultar novamente. Quando houver uma versão, siga a instalação indicada pelo navegador.</p></article>
        </section>
        <h2 class="section-title">Atalhos de teclado</h2><section class="shortcuts">
          <div class="shortcut"><span>Navegar ou pesquisar</span><span class="keys"><span class="kbd">Ctrl</span><span class="kbd">L</span></span></div>
          <div class="shortcut"><span>Nova aba</span><span class="keys"><span class="kbd">Ctrl</span><span class="kbd">T</span></span></div>
          <div class="shortcut"><span>Reabrir aba fechada</span><span class="keys"><span class="kbd">Ctrl</span><span class="kbd">Shift</span><span class="kbd">T</span></span></div>
          <div class="shortcut"><span>Fechar aba</span><span class="keys"><span class="kbd">Ctrl</span><span class="kbd">W</span></span></div>
          <div class="shortcut"><span>Alternar abas</span><span class="keys"><span class="kbd">Ctrl</span><span class="kbd">Tab</span></span></div>
          <div class="shortcut"><span>Tela cheia</span><span class="keys"><span class="kbd">F11</span></span></div>
          <div class="shortcut"><span>Recarregar</span><span class="keys"><span class="kbd">F5</span></span></div>
          <div class="shortcut"><span>Salvar favorito</span><span class="keys"><span class="kbd">Ctrl</span><span class="kbd">D</span></span></div>
        </section>
        <div class="foot">Os dados de navegação ficam no perfil local. Para relatar uma falha, anote o site e a ação que a causou. O registro de falhas fica em <b>%LOCALAPPDATA%\NeuraPlay\diagnostics\crash.log</b>.</div>
        </main></body></html>
        """;
}

