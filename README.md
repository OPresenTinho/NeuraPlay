# Neura Play

Navegador para Windows com abas, favoritos, histórico e recursos voltados a jogos web. O conteúdo das páginas usa o Microsoft Edge WebView2.

## O que funciona

- Abas e sessão restauradas localmente ao abrir o app; Ctrl+T, Ctrl+W, Ctrl+Tab e Ctrl+L.
- Pop-ups iniciados por uma ação do usuário são encaminhados a uma nova guia no mesmo perfil, mantendo `window.opener` e `postMessage`; ao fechar o pop-up, o Neura volta à guia original. Solicitações automáticas de novas janelas são bloqueadas para evitar pop-ups sem controle. O Google pode bloquear OAuth em WebViews incorporados por política própria, e o Neura não tenta contornar essa restrição.
- Guia anônima com Ctrl+Shift+N; usa um perfil WebView2 temporário, não grava histórico/favoritos/sessão e remove os dados temporários ao fechar a última guia anônima ou ao sair do app.
- Vários perfis locais, cada um com cookies, abas, histórico, favoritos e senhas próprios. Guias de perfis diferentes podem ficar na mesma janela, com o nome do perfil marcado em cada guia, ou o perfil pode ser aberto em uma janela separada.
- Favoritos na barra abaixo do endereço; Ctrl+D salva ou remove a página. Ctrl+H abre o histórico, onde é possível apagar os registros com confirmação.
- Senhas importadas do Chrome ou salvas no Cofre Neura aparecem como sugestões ao focar campos de login em HTTPS no mesmo domínio; é preciso escolher a conta e o formulário não é enviado automaticamente.
- Gerenciador de extensões por perfil, com ação para abrir a interface declarada pela extensão em uma janela pop-up própria do Neura. Extensões que dependem de pontos de interface nativos do navegador podem ter limitações no WebView2.
- Busca configurável entre Google, Bing e DuckDuckGo.
- Tentativa de recuperação da página quando o processo de renderização do WebView2 falha.
- Bloqueador integrado uBlock Origin Lite com botão para ativar/desativar e listas uBlock, EasyList, EasyPrivacy e Peter Lowe; a preferência fica salva entre sessões.
- Exceção por site: na página aberta, o botão **Desativar neste site** permite anúncios no domínio e nos subdomínios; a opção **Ativar bloqueio neste site** remove a exceção. A lista é salva no perfil e as mudanças de filtragem se aplicam a novas requisições; recarregue a página quando isso for seguro. Indisponível nas guias anônimas.
- Verificação diária de novas versões do Neura Play; quando há uma versão nova, o usuário pode baixar, instalar e reiniciar o navegador pelo próprio app.
- Modo gamer opcional que define os processos WebView2 como “Acima do normal”. Isso não garante mais FPS e pode reduzir a resposta de outros programas.
- Cofre de senhas do Neura Play, com adição manual, importação de CSV do Chrome e backup manual criptografado de favoritos e senhas.

## Segurança e limites

O conteúdo web usa o Microsoft Edge WebView2 Evergreen Runtime, que recebe atualizações do mecanismo e correções de segurança da Microsoft. Uma atualização baixada enquanto o Neura Play está aberto só será usada depois que o navegador for reiniciado. O motor é compartilhado com o Edge, mas o Neura Play tem sua própria interface e precisa definir as políticas do aplicativo; isso não torna todos os recursos de proteção e gerenciamento do Edge automaticamente disponíveis aqui. [Documentação do runtime Evergreen](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution) · [Boas práticas de segurança do WebView2](https://learn.microsoft.com/microsoft-edge/webview2/concepts/security).

O Neura Play pede confirmação para câmera, microfone, localização, notificações, leitura da área de transferência, múltiplos downloads automáticos, acesso a arquivos e sensores. A solicitação só pode ser aceita quando parte de HTTPS (ou localhost) e de uma ação recente do usuário; a decisão vale apenas para aquela solicitação e não fica gravada no perfil. Aberturas de outros aplicativos por links externos também exigem confirmação, e links de páginas web para arquivos locais são bloqueados. A validação TLS padrão do WebView2 permanece ativa: o Neura Play não ignora erros de certificado.

Para compatibilidade com jogos, scripts e recursos web continuam habilitados; o Neura também usa mensagens web para o preenchimento de senhas, validando a origem HTTPS antes de agir. Isso reduz pedidos inesperados de acesso e ações silenciosas do site, mas não elimina vulnerabilidades do navegador ou golpes em páginas. Mantenha o Windows e o WebView2 atualizados e continue usando o Microsoft Defender ou outra proteção do Windows.

## Backup manual em outro PC

O Neura Play não entra na conta Google nem se conecta à API do Drive. O botão **Exportar backup** cria um arquivo `.npvault` criptografado; você pode enviá-lo manualmente pelo site do Google Drive, por um pendrive ou por outro meio. No outro PC, baixe o arquivo, abra **Cofre Neura > Restaurar backup** e digite a senha mestra usada para criá-lo. A restauração mescla os favoritos e as senhas do arquivo com os dados locais.

O backup inclui favoritos e senhas guardados no Cofre Neura. Não inclui cookies, senhas nativas do WebView2, contas conectadas a sites, histórico, abas abertas nem outros dados do perfil. Esses outros dados continuam locais neste PC.

Em **Configurações > Conta Google entre perfis**, um perfil pode optar por abrir páginas Google usando o armazenamento WebView2 do perfil **Padrão**. Assim, a lista de contas e os dados dos serviços Google são os mesmos; os demais sites continuam usando o armazenamento separado de cada perfil. O salvamento nativo de senhas fica desligado nas páginas Google compartilhadas, e o Cofre Neura continua separado. Esse recurso é local neste PC, não sincroniza com a nuvem, e fluxos de login que saem do Google para outro site podem pedir uma nova autenticação.

O arquivo usa AES-256-GCM com chave derivada da senha mestra por PBKDF2-HMAC-SHA256 e salt aleatório. **A senha mestra não pode ser recuperada.** Guarde-a separadamente; quem tiver o arquivo e a senha poderá abrir o backup. O arquivo já sai criptografado do Neura Play antes de você enviá-lo ao Drive.

## Senhas e importação do Chrome

O **Cofre Neura** guarda senhas adicionadas manualmente ou importadas e permite sugerir o preenchimento em páginas HTTPS. O salvamento nativo de senha do WebView2 continua no perfil local e não é transferido ao cofre. Cookies e sessões de sites permanecem locais, exceto quando o compartilhamento Google entre perfis é ativado explicitamente.

Para importar: no Chrome, exporte as senhas em CSV; no Neura Play, escolha **Importar Chrome CSV** e selecione esse arquivo. O CSV contém senhas em texto legível. O Neura Play avisa antes de importar, não apaga o arquivo original e recomenda que você o exclua manualmente logo depois.

## Dados e requisitos

- Windows 10/11 x64, .NET 8 Desktop Runtime e Microsoft Edge WebView2 Runtime.
- O perfil padrão fica em %LOCALAPPDATA%\NeuraPlay; os demais ficam em %LOCALAPPDATA%\NeuraPlay\Profiles\<id>. Cada um tem sessão, histórico, favoritos, dados WebView2 e cofre próprios.
- Guias anônimas usam %LOCALAPPDATA%\NeuraPlay\PrivateSessions durante a sessão e são removidas ao fechar; sobras de uma falha anterior são limpas na próxima abertura.
- O cofre local e os backups `.npvault` contêm somente dados criptografados; a senha mestra usada localmente fica protegida pelo Windows DPAPI.
- O modo gamer não limita artificialmente a quantidade de abas ou RAM. Cada página e jogo usa seus próprios recursos; em PCs com 4 GB, muitas páginas pesadas ainda podem pressionar a memória.
- O bloqueador usa regras declarativas da versão uBlock Origin Lite 2026.1204.2038. As listas incluídas são atualizadas junto com novas versões do Neura Play; elas não são baixadas em segundo plano. Anúncios inseridos pelo próprio serviço ou mudanças na plataforma podem escapar, inclusive no YouTube; vídeos de recompensa podem ser afetados. Se a extensão não carregar, o app usa a lista local básica de compatibilidade.
- O uBlock Origin Lite é software de terceiros licenciado sob GPL-3.0. O pacote original, com licença e créditos, está em `ThirdParty/uBOLite-edge.zip`; consulte também `ThirdParty/NOTICE-uBOLite.md`.

## Compilar

Com o SDK .NET 8:

```powershell
dotnet restore .\NeuraPlay.csproj
dotnet build .\NeuraPlay.csproj -c Release
dotnet publish .\NeuraPlay.csproj -c Release --no-restore
```

O executável publicado nesta entrega requer o .NET 8 Desktop Runtime instalado; não é autocontido. O projeto usa WPF e o pacote NuGet `Microsoft.Web.WebView2`.

## Atualizações e publicações no GitHub

O atualizador consulta uma vez por dia o manifesto `NeuraPlay-update.json` da release estável em `OPresenTinho/NeuraPlay`. Essa consulta usa o download público do GitHub, sem a API REST sujeita ao limite compartilhado. Quando encontra uma versão mais nova, mostra um aviso; se o usuário aceitar, baixa o instalador por HTTPS, confere o tamanho e o SHA-256, fecha o Neura Play, atualiza os arquivos do programa e o reabre. Os dados do navegador ficam em `%LOCALAPPDATA%\NeuraPlay`, fora da pasta que é substituída.

A verificação automática vale para instalações feitas pelo instalador e registradas no Windows. A versão 1.0.8 troca a consulta da API pelo manifesto da release; quem usa 1.0.7 ou anterior precisa instalar 1.0.8 uma vez manualmente. Depois disso, o próprio app oferece as versões futuras. O usuário sempre confirma a instalação no aviso.

O GitHub Actions compila e executa a verificação do cofre em cada alteração da branch `main`. Para publicar uma versão, aumente `Version` em `NeuraPlay.csproj` e `installer/NeuraPlay.Setup.csproj`, envie a alteração e crie/envie uma tag estável no formato `vMAJOR.MINOR.PATCH` (por exemplo `v1.1.0`). O workflow compila um instalador Windows independente, testa se ele extrai o payload com a versão correta, gera e valida o manifesto de atualização e cria a release com ambos os arquivos anexados. O repositório e as releases precisam ser públicos para que os PCs baixem os arquivos sem login; isso também torna o código-fonte visível.

## Verificação

Para executar o smoke test do cofre:

```powershell
dotnet run --project .\tools\VaultSmokeTests\VaultSmokeTests.csproj -c Release
```

O teste verifica criptografia e descriptografia, rejeição de senha errada, ausência dos segredos em texto legível, campos CSV entre aspas, mesclagem/remoção ao restaurar arquivos de PCs diferentes e proteção local com DPAPI. A medição nesta máquina de desenvolvimento foi cerca de 0,42 s para criptografar e 0,33 s para descriptografar um cofre de teste pequeno. Isso não é benchmark de um PC de 4 GB; o tempo real depende do processador. O uso de RAM/FPS em jogos precisa ser medido no PC do usuário.
