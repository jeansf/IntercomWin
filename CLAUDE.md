# IntercomWin — guia para quem for mexer no código

App de bandeja (WPF, .NET 8) que atende o interfone: é um softphone SIP que se registra como ramal (igual a um TVIP 3000 da Intelbras) ou recebe chamadas direto por IP, toca a campainha, mostra a câmera do porteiro (RTSP), atende e abre a porta por DTMF. Mesmo estilo visual e convenções dos projetos irmãos NotchyWin, AudioWin e SecurityWin. O guia do usuário está em `README.md` (prints em `docs/`).

O dono do projeto fala português: responda, nomeie textos da interface e escreva comentários em português do Brasil.

## Compilar e rodar

```powershell
Get-Process IntercomWin -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet publish "src\IntercomWin.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "dist"
Start-Process ".\dist\IntercomWin.exe"
```

- Mesmo comando do `COMPILAR.bat`. Feche o app antes (exe travado). Instância única (mutex `IntercomWin.SingleInstance`); uma segunda cópia avisa a primeira (evento `IntercomWin.Abrir`) para abrir a janela e se fecha.
- `--bandeja`: inicia só na bandeja (é o que o "iniciar com o Windows" grava no `Run`). Sem argumento, abre a janela. A **primeira execução liga o iniciar com o Windows** (o interfone só toca com o app aberto) e abre as Configurações.
- O aviso `WFAC010` é inofensivo. Erros de XAML só aparecem quando a janela abre: depois de mexer em XAML, rode o `--captura` e olhe as imagens.
- Logs: `%AppData%\IntercomWin\log.txt` (`Log.Error(ex)` / `Log.Info(...)`, em `Settings.cs`). Nunca registre senhas nem o `StreamAddress.Mrl` do vídeo (tem usuário e senha); use `Safe`. As mensagens SIP vão sempre para `sip.log` (vira `sip.old.log` aos 2 MB), com o `response=`/`cnonce=` do digest trocados por `***`.

### Modos escondidos

- `IntercomWin.exe --teste-chamada <saida.txt>` (`SelfTest.cs`): **teste de ponta a ponta sem porteiro**. Pasta de dados temporária; um registrar falso (desafio de senha digest) e um porteiro simulado (SIPSorcery em 127.0.0.1, portas 15060/15062/15064) conferem: registro e senha errada, chamada pelo contato registrado, tocou, atendeu, áudio nos dois sentidos (o porteiro manda senoide; `audioRecebidoPico` ~32000), código da porta por RFC 2833 (`#21#`) e por SIP INFO (`*9`), desligar, visitante desistindo (perdida), segunda chamada durante uma chamada (486 ocupado) e não perturbe (603) e os atalhos (o app liga para o porteiro simulado e digita `1` sozinho ao atender; tecla manual `2` pelo teclado). Grava `chave=valor` e `<saida>.sip.log` (mensagens SIP, sem senha em texto). Usa o microfone e o alto-falante padrão de verdade (toca a senoide por ~6 s) e mostra o aviso de chamada na tela. **Rode depois de mexer em `Phone.cs` ou `Audio.cs`**; todas as linhas devem dar `True`.
- `IntercomWin.exe --teste-ligar <numero> <saida.txt>` (`SelfTest.RunDial`): **liga de verdade** com a conta salva nas Configurações (porta local 15070, histórico e log em pasta temporária; pode rodar com o app aberto). Grava `atendeu=`, pacotes de áudio e `<saida>.sip.log`. Use para diagnosticar a central real (ex.: `--teste-ligar 71 saida.txt` chama o TVIP).
- `IntercomWin.exe --captura <pasta>` (`DemoCapture.cs`): salva `principal.png`, `principal-recolhida.png`, `chamada-tocando.png`, `chamada-atendida.png`, `chamada-teclado.png` e `configuracoes.png` com dados de exemplo (sem rede). Use para **regerar os prints de `docs/`**.

## Instalador e CI

- Repositório previsto: `git@github.com:jeansf/IntercomWin.git`. Licença MIT (`LICENSE`), autor Jean Fernandes (@jeansf). Git nesta máquina: MinGit em `%USERPROFILE%\Tools\MinGit\cmd\git.exe` (fora do PATH), push via SSH.
- `installer/`: WiX Toolset 5 (`IntercomWin.Installer.wixproj` + `Package.wxs`), mesmo molde dos irmãos. MSI **por usuário** em `%LocalAppData%\Programs\IntercomWin`, atalho no menu Iniciar, `util:CloseApplication`, abre o app no fim. O `Run` é gravado pelo app na primeira execução (não pelo MSI). **Nunca mude o `UpgradeCode`** (`55FBB673-…`); não reutilize GUIDs fixos.
- `installer/build.ps1 -Version X.Y.Z`: publica self-contained em `publish/` e gera `out/IntercomWin-X.Y.Z-x64.msi`. Mesmo script do CI.
- `.github/workflows/build.yml`: push na `main` publica Release `v<maior>.<menor>.<run>`; tag `vX.Y.Z` publica essa versão; PR só compila.
- O WiX falha com `WIX0216 ... 0x57` se a pasta do projeto tiver caminho muito longo: gere o MSI de uma pasta com caminho curto.

## SIP (o que é diferente dos irmãos)

- **SIPSorcery 10** (SIP + RTP). O `SIPSorceryMedia.Windows` novo só existe para .NET 10, então o áudio é próprio, com **NAudio** (`Audio.cs`): `MicSource` (WaveIn 8 kHz → G.711) e `SpeakerSink` (G.711 → `BufferedWaveProvider` → WaveOut) implementam `IAudioSource`/`IAudioSink`. Só **PCMU e PCMA** (`AudioDevices.Formats`): é o que os porteiros falam. A fonte dispara `OnAudioSourceEncodedFrameReady` se houver assinante (é o que a `VoIPMediaSession` 10 usa), senão `OnAudioSourceEncodedSample`. Nomes dos alto-falantes vêm de `waveOutGetDevCapsW` direto (o `WaveOut` do NAudio com nomes fica no pacote WinForms). Dispositivo salvo por nome; sumiu → padrão (-1).
- **`Phone.cs`** é o telefone: um `SIPTransport` UDP na `portaLocal`, registro (`SIPRegistrationUserAgent`, tenta para sempre a cada 30 s) no modo `servidor`, e **um `SIPUserAgent` por chamada** (descartado no fim e trocado por um novo, para pedidos atrasados da chamada velha não se misturarem). Fluxo: INVITE → `AcceptCall` + 180 → `Answer(uas, VoIPMediaSession)`; `CallState` = `None/Ringing/Calling/Active`; `Finish` grava o `CallRecord` e solta o áudio. Use só na thread da interface; eventos do SIPSorcery entram por `OnUi(gen, …)` (`_gen` invalida callbacks depois de reiniciar a linha).
- **Ocupado**: com chamada ativa o `SIPUserAgent` **ignora** INVITE novo (nem responde). Por isso há um handler no próprio transporte que responde 486 quando `_busy == 1` e o Call-ID não é o da chamada atual (`_callId`, para retransmissão do INVITE dela não virar ocupado).
- **Reiniciar a linha** (salvar configurações): o `Stop` des-registra e fecha o transporte em segundo plano (`_closing`); o `Start` espera essa tarefa antes de abrir a mesma porta. Falha ao abrir a porta vem como `ApplicationException` (não `SocketException`). No modo `servidor` cai para uma porta livre; no `direto` vira erro na tela.
- `App.SaveSettings` só reinicia a linha se mudou algo do registro (`LineKey`); o resto (códigos, não perturbe, som) entra com `Phone.UpdateOptions` sem derrubar a chamada.
- **DTMF da porta** (`OpenDoor`): RFC 2833 = `SIPUserAgent.SendDtmf` (0-9, `*`=10, `#`=11, A-D=12-15) com 120 ms entre teclas; SIP INFO = `application/dtmf-relay` (`Signal=x`) por `SIPNonInviteTransaction`, 250 ms entre teclas. Depois toca um bip (`Ringer.Beep`) e, com `desligarAposAbrir`, desliga em 2,5 s.
- **Atalhos** (`Settings.Shortcuts`, chave `atalhos`, classe `Shortcut`): `Dial(numero, nome, digitos)`; com `digitos`, o `Dial` espera `AutoDigitsDelayMs` (1 s) depois de atenderem e chama `SendCode` (mesmo caminho do `OpenDoor`: conta como porta aberta, bip, desligar depois). Padrões: Portaria 00, Guarita 90, Abrir porta 00+1, Abrir portão 00+2 (é como funciona a portaria do dono). Lista ausente no JSON = padrões; lista vazia = sem atalhos. O teclado do aviso usa `SendKey` (não conta como porta aberta).
- **Chamada de saída**: nunca `ua.Call(dst, usuário, senha, ...)` (manda `From: sip:thisis@anonymous.invalid`); use `BuildCallDescriptor` (From = ramal@servidor). `BuildDestination`: cuidado, `IPAddress.TryParse("71")` aceita número puro (0.0.0.71) e o INVITE ia para `sip:71`, sem servidor (foi o bug "não disca"). `BuildDestinationAsync` troca o nome do servidor pelo IP (registro A) e põe a porta, para o SIPSorcery não depender de SRV.
- **OPTIONS** (qualify do Asterisk/Issabel): respondido com 200 no handler do transporte; sem isso a central marca o ramal como inalcançável e não entrega chamadas.
- `media.AcceptRtpFromAny = true`: porteiros atrás de NAT às vezes mandam RTP de outra porta.
- Chamada que toca 60 s sem atender vira perdida (480). "Não perturbe" responde 603 sem criar diálogo e grava "recusada".
- Testado com a central real do dono (Issabel 4.1 na nuvem, ramais de 8 dígitos e atalhos curtos 71/00/90): registro, OPTIONS e ligação para o TVIP (71) com áudio nos dois sentidos. Ainda não testado: porteiro chamando o computador por essa central e abrir a porta de verdade. O manual diz que o TVIP 3000 **UN** usa "SIP proprietário baseado na RFC 3261" e o **WiFi** SIP 2.0 padrão: se aparecer incompatibilidade, compare o `<saida>.sip.log` com uma captura (Wireshark) do TVIP.

## Vídeo

- Só por **RTSP** (a chamada SIP leva só o áudio; o `VoIPMediaSession` recusa a faixa de vídeo do porteiro). `Video.cs` é o `CameraPlayer` do SecurityWin (LibVLC com callbacks → `WriteableBitmap`, reconexão, buffer automático; **nunca** `Stop()`/`Dispose()` do `MediaPlayer` na thread da interface; **nunca** `:no-audio`, os Dahua não mandam vídeo sem a faixa de áudio). Sempre TCP (`:rtsp-tcp`). Ao mexer, veja o `CLAUDE.md` do SecurityWin.
- `DoorVideo.cs`: tipo `intelbras` = `rtsp://host:porta/cam/realmonitor?channel=N&subtype=0|1` (linha Dahua; o aviso usa `subtype=1`, a janela principal `0`); `rtsp` = endereço completo.
- O csproj exclui plugins do VLC que não são usados (mesma lista do SecurityWin).

## Armadilhas

- WPF + WinForms juntos (WinForms só no ícone da bandeja, com alias `WinForms.`/`Drawing.`). `ImplicitUsings` desligado, `Nullable` ligado. `MediaPlayer` existe no WPF e no LibVLC: em `Video.cs` há um alias.
- Alvo `net8.0-windows10.0.17763.0`, x64 (LibVLC).
- Não chame uma classe de `Startup` (colide com o evento `Application.Startup`): por isso é `AutoStart`.
- Valores de texto comparados como string: `modo` = `servidor|direto`, `Shortcut.Icon` = `ligar|seguranca|porta|portao`, `metodoDtmf` = `rfc2833|info`, `videoTipo` = `nenhum|intelbras|rtsp`, `CallRecord.Kind` = `recebida|perdida|feita|recusada`. Mudou um valor? Grep em todos os usos (inclusive `Settings.Normalize`).
- `SettingsWindow.Build()` cria um `Settings` do zero: campo novo esquecido ali volta ao padrão ao salvar (o `HistoryOpen`, que não tem campo na tela, é copiado do atual).
- **Moldura**: a `MainWindow` é janela sólida com `WindowChrome` + `Native.StyleWindow` (cantos, contorno e sombra do Windows 11), como a principal do SecurityWin. As outras (`CallWindow`, `SettingsWindow`) são transparentes com cartão próprio (`Margin=14` + sombra) e **não** chamam `StyleWindow`: juntar os dois faz o Windows desenhar um contorno em volta da margem transparente, fora do cartão. No `--captura`, a principal usa `SaveFramed` (imita a moldura do Windows).
- O aviso (`CallWindow`) é `WS_EX_NOACTIVATE` (não rouba o foco): não dá para digitar nele.

## Arquitetura (`src/`)

| Arquivo | Papel |
|---|---|
| `App.xaml(.cs)` | Entrada. Instância única, `App.Settings`/`History`/`Phone`, bandeja, campainha (`Ringer`) e aviso conforme `Phone.CallChanged`, histórico em `CallFinished` (balão de perdida se nenhuma janela estava aberta), `ShowMain()`, `OpenSettings()`, `SaveSettings(s)`, `ToggleDoNotDisturb()`, `--captura`, `--teste-chamada`, `--bandeja`. |
| `Settings.cs` | `Settings` (`config.json`, chaves em português, `Normalize()`, `CleanDtmf`), `Secret` (DPAPI), `Log`. |
| `Phone.cs` | Telefone SIP (acima): linha (`LineState`/`LineText`), chamada (`CallState`, `CallInfo`), `Answer/Reject/Hangup/Dial/OpenDoor`, `Muted`, `LocalAddresses()`. |
| `Audio.cs` | `AudioDevices` (listas e números), `MicSource`, `SpeakerSink`, `Ringer` (campainha sintetizada em laço + bip). |
| `CallHistory.cs` | `CallRecord` (textos e ícones para a lista) e `CallHistory` (`historico.json`, máx. 200, `UnseenMissed`). |
| `DoorVideo.cs` | `StreamAddress` e montagem do endereço RTSP do porteiro. |
| `Video.cs` | `VideoEngine` + `CameraPlayer` (do SecurityWin). |
| `CallWindow.xaml(.cs)` | Aviso no canto: vídeo (ou campainha pulsando), quem é, Recusar/Atender, Mudo/Abrir porta/Abrir portão/Teclado/Desligar, cronômetro; "Abrir porta" tocando já atende. Some 1,8 s depois do fim. O X esconde e silencia (a chamada segue). |
| `MainWindow.xaml(.cs)` | Estado da linha, "Ver câmera", botões de atalho (grade 2 colunas), campo + "Chamar", histórico (Limpar com segundo clique; o título recolhe a lista, `historicoAberto`, e mostra um selo de perdidas não vistas). `SizeToContent="Height"`: recolher encolhe a janela. Fechar = esconder. |
| `SettingsWindow.xaml(.cs)` | Conta (servidor × direto, mostra o IP local), atalhos (linhas montadas no código, ícone troca no clique), porta (códigos, método, desligar depois), vídeo (com Testar), som (escolha de dispositivo por menu, teste da campainha), geral. |
| `TrayIcon.cs` | Ícone com bolinha de estado (desenhada sobre o `app.ico`), menu escuro (atalhos recolocados a cada abertura), balões. Clique = aviso (se houver chamada) ou janela. |
| `SelfTest.cs`, `DemoCapture.cs` | Modos escondidos (acima). |
| `Theme.xaml` | Tema dos irmãos + `CallBtn` (botão redondo com legenda no `Tag`), pincéis `Green`/`Red`. |
| `Native.cs` | Moldura escura, janela sem ativação, piscar, abrir URI, `AutoStart`. |
| `Updater.cs` | Atualização automática pelo GitHub (mesmo código do NotchyWin, AudioWin e SecurityWin; só mudam `AppName` e o namespace): 20 s após abrir e a cada 6 h lê `releases/latest` de `jeansf/IntercomWin`, compara com a versão do exe (`-p:Version`), baixa o `.msi` para `%TEMP%\IntercomWin-update`, confere tamanho e `digest` SHA-256, grava a marca `%TEMP%\IntercomWin-atualizado.txt` (versão + se a janela estava aberta), roda `msiexec /i … /qn` e chama `App.Quit()`. **Nunca durante uma chamada** (`inUse` = `Phone.Call != None`: adia 10 min, conferido antes e depois do download). O MSI reabre sem `--bandeja`: `TakeUpdatedMarker` mantém na bandeja se a janela estava fechada e avisa "atualizado". Só atualiza a cópia instalada (`HKCU\Software\IntercomWin\InstallPath`). Opção `atualizarAutomaticamente` (Configurações › Geral e menu da bandeja), "Procurar atualizações" e versão no topo do menu; avisos por `TrayIcon.Balloon`. **A API pública do GitHub só enxerga Releases de repositório público** (privado = 404, logado). |

## Histórico

- 2026-12-14: versão inicial (ramal SIP ou IP direto, aviso com vídeo RTSP, abrir porta por DTMF RFC 2833/SIP INFO, chamar o porteiro, histórico, não perturbe, bandeja, MSI e CI). Testado com `--teste-chamada` (registrar e porteiro simulados); ainda não com um porteiro real.

Ao fazer uma mudança relevante, acrescente uma linha neste histórico.
- 2026-12-14: atalhos editáveis (Portaria 00, Guarita 90, Abrir porta/portão = ligar 00 e digitar 1/2 ao atender) na janela e na bandeja, substituindo o `enderecoPorteiro`; teclado na chamada; códigos da porta com padrão `1`/`2`. Testado com `--teste-chamada`.
- 2026-12-14: corrigido "não disca": ramal curto virava `sip:71` (IPAddress.TryParse), From `anonymous.invalid`, OPTIONS sem resposta. Novo `sip.log` permanente e `--teste-ligar`. Testado ligando de verdade para o TVIP (71) pela central real (Issabel na nuvem).
- 2026-12-14: janela principal sem o contorno extra (agora `WindowChrome` sólida, como o SecurityWin).
- 2026-12-14: "Últimas chamadas" recolhível (lembrado em `historicoAberto`, selo de perdidas, janela encolhe).
- 2026-12-14: histórico do git reescrito (force push) antes de abrir o repositório: autor com e-mail noreply (o repo tem `user.email` local = `jeansf@users.noreply.github.com`; nunca comitar com o Gmail). Backup do histórico antigo em `Downloads\_backup-git` (fora do repo).
- 2026-12-14: atualização automática pelas Releases do GitHub (`Updater.cs`, opção `atualizarAutomaticamente` em Configurações › Geral, "Procurar atualizações", versão no topo do menu da bandeja; adia durante chamada).
