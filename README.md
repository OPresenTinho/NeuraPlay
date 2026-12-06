# Neura Play

Navegador para Windows com abas, favoritos, histórico e recursos voltados a jogos web. O conteúdo das páginas usa o Microsoft Edge WebView2.

## O que funciona

- Abas e sessão restauradas localmente ao abrir o app; Ctrl+T, Ctrl+W, Ctrl+Tab e Ctrl+L.
- Favoritos na barra abaixo do endereço; Ctrl+D salva ou remove a página. Ctrl+H abre o histórico, onde é possível apagar os registros com confirmação.
- Senhas importadas do Chrome ou salvas no Cofre Neura aparecem como sugestões ao focar campos de login em HTTPS no mesmo domínio; é preciso escolher a conta e o formulário não é enviado automaticamente.
- Busca configurável entre Google, Bing e DuckDuckGo.
- Tentativa de recuperação da página quando o processo de renderização do WebView2 falha.
- Bloqueador integrado uBlock Origin Lite com botão para ativar/desativar e listas uBlock, EasyList, EasyPrivacy e Peter Lowe; a preferência fica salva entre sessões.
- Verificação diária de novas versões do Neura Play; quando há uma versão nova, o usuário pode baixar, instalar e reiniciar o navegador pelo próprio app.
- Modo gamer opcional que define os processos WebView2 como “Acima do normal”. Isso não garante mais FPS e pode reduzir a resposta de outros programas.
- Cofre de senhas do Neura Play, com adição manual, importação de CSV do Chrome e sincronização criptografada de favoritos e senhas entre PCs.

## Configurar sincronização entre PCs

1. Instale e conecte o **Google Drive para computador** à mesma conta Google em cada PC.
2. No Neura Play, clique em **Sincronizar Google Drive** e escolha uma pasta dentro da localização do Drive. Escolha a mesma pasta nos demais PCs.
3. Crie uma senha mestra de pelo menos 12 caracteres no primeiro PC. Nos outros, use a mesma senha para desbloquear o cofre.
4. Deixe o Drive concluir a sincronização. O Neura Play combina os arquivos dos PCs ao iniciar (quando o cofre já está desbloqueado) e ao salvar favoritos ou senhas; também há sincronização manual no cofre.

O Neura Play grava um arquivo independente por PC, para evitar que dois computadores sobrescrevam o mesmo arquivo. Favoritos e senhas são criptografados localmente com AES-256-GCM antes de serem gravados na pasta. A chave é derivada da senha mestra com PBKDF2-HMAC-SHA256 e salt aleatório. O Neura Play não recebe sua senha da conta Google nem usa uma API do Google Password Manager.

**A senha mestra não pode ser recuperada.** Se esquecê-la, os arquivos da nuvem não podem ser abertos. Ela não é enviada ao Drive; o Windows guarda uma cópia local protegida para que o cofre possa sincronizar automaticamente nesse usuário do Windows. Em um PC novo, o app pedirá a senha mestra.

O Drive para computador pode transmitir ou espelhar arquivos. Se estiver no modo de transmissão, marque a pasta/arquivos do cofre como disponíveis offline para usá-los sem conexão. A sincronização em nuvem só termina quando o próprio Drive conclui o envio; o Neura Play grava e lê a pasta local escolhida.

## Senhas e importação do Chrome

O **Cofre sincronizado** guarda senhas adicionadas manualmente ou importadas e permite copiar usuário e senha. O preenchimento automático e o salvamento nativo de senha do WebView2 são separados e continuam no perfil local deste PC; eles não são transferidos automaticamente ao cofre. Cookies, contas conectadas e sessões de sites também não são sincronizados.

Para importar: no Chrome, exporte as senhas em CSV; no Neura Play, escolha **Importar Chrome CSV** e selecione esse arquivo. O CSV contém senhas em texto legível. O Neura Play avisa antes de importar, não apaga o arquivo original e recomenda que você o exclua manualmente logo depois.

## Dados e requisitos

- Windows 10/11 x64, .NET 8 Desktop Runtime e Microsoft Edge WebView2 Runtime.
- Sessão, histórico, favoritos locais, perfil WebView2 e cache da senha mestra ficam em `%LOCALAPPDATA%\NeuraPlay`.
- O cofre local criptografado fica na mesma pasta de dados; as cópias para sincronização ficam na pasta do Drive escolhida.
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

O teste verifica criptografia e descriptografia, rejeição de senha errada, ausência dos segredos em texto legível, campos CSV entre aspas, mesclagem/remoção entre PCs e proteção local com DPAPI. A medição nesta máquina de desenvolvimento foi cerca de 0,42 s para criptografar e 0,33 s para descriptografar um cofre de teste pequeno. Isso não é benchmark de um PC de 4 GB; o tempo real depende do processador. O uso de RAM/FPS em jogos e o envio por uma conta Google precisam ser medidos no PC do usuário, pois não há uma conta Drive conectada nesta sessão.
