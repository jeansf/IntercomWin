# IntercomWin

Atenda o interfone pelo computador. O IntercomWin fica na bandeja do Windows como um **ramal SIP**, igual a um
terminal TVIP 3000 da Intelbras: quando alguém toca no porteiro, aparece um aviso no canto da tela com a
câmera da rua, e você atende, fala, **abre a porta** e desliga sem levantar da mesa.

Mesmo visual e jeito de usar do [NotchyWin](https://github.com/jeansf/NotchyWin), do
[AudioWin](https://github.com/jeansf/AudioWin) e do [SecurityWin](https://github.com/jeansf/SecurityWin).

<p align="center">
  <img src="docs/chamada-tocando.png" width="380" alt="Aviso de chamada tocando" />
  <img src="docs/chamada-atendida.png" width="380" alt="Chamada atendida" />
</p>

## O que faz

- **Toca o interfone no computador**: campainha "dim-dom" e um aviso no canto (não rouba o foco de quem está digitando).
- **Atender, recusar, mudo e desligar**, com o som pelo microfone e alto-falante que você escolher.
- **Abrir a porta** (e uma segunda fechadura, como o portão): o app digita o código DTMF que o porteiro espera.
  Clicar em "Abrir porta" com a chamada tocando já atende e abre.
- **Câmera do porteiro** durante a chamada e quando quiser (botão "Ver câmera"), por RTSP.
- **Atalhos** na janela e no menu da bandeja, todos editáveis: **Portaria** (ramal 00), **Guarita** (90, segurança),
  **Abrir porta** e **Abrir portão** (ligam para 00 e digitam 1 ou 2 sozinhos assim que atendem).
- **Teclado** na chamada, para discar uma opção à mão (ex.: a portaria pede "disque 1").
- **Ligar** para qualquer ramal ou IP pelo campo da janela.
- **Histórico** das chamadas (atendidas, perdidas, porta aberta) e aviso de chamada perdida na bandeja. Clique em
  "Últimas chamadas" para recolher a lista e deixar a janela mais baixa (as perdidas novas aparecem num selo vermelho).
- **Não perturbe**: recusa as chamadas sem tocar.
- Inicia com o Windows (só na bandeja), porque o interfone só toca aqui com o app aberto.

<p align="center"><img src="docs/principal.png" width="440" alt="Janela principal" /></p>

## Como ligar no interfone

Abra **Configurações** (engrenagem na janela, ou menu da bandeja) e escolha um dos dois jeitos:

### 1. Ramal num servidor SIP (recomendado)

O computador vira um ramal da central, como um TVIP 3000 registrado no servidor SIP do condomínio
(CIP 850, Unniti, Asterisk, IAD 100…).

1. Peça ao instalador (ou crie na central) um **ramal livre com senha**, por exemplo `1001`.
2. Preencha **Servidor SIP** (IP da central), **Porta** (normalmente 5060), **Ramal** e **Senha**.
3. No porteiro, configure a tecla/apartamento para **chamar esse ramal** (ou ponha o ramal num grupo junto com o TVIP).

A bolinha verde e o texto "Ramal 1001 registrado em …" mostram que está pronto.

### 2. Sem servidor (IP direto)

Igual ao TVIP na "solução sem servidor SIP": o porteiro liga direto para o IP do computador.

1. Escolha **Sem servidor (IP direto)**. A tela mostra o IP deste computador (ex.: `192.168.1.30`).
2. No porteiro, cadastre esse IP como destino da chamada (porta SIP 5060).
3. Reserve esse IP no roteador (DHCP fixo), senão ele pode mudar e o porteiro para de achar o computador.

Só funciona na mesma rede do porteiro, e nenhum outro softphone pode estar usando a porta 5060.

### Abrir a porta

Em **Abrir a porta**, informe o **código da fechadura** exatamente como está no porteiro (no XPE da Intelbras,
o campo "Desbloquear por DTMF"), por exemplo `#21#` ou `1`. Se a porta não abrir, troque o método de
**RFC 2833** para **SIP INFO**. "Desligar depois de abrir" encerra a chamada 2,5 s depois.

### Atalhos

Em **Atalhos**, cada linha vira um botão na janela principal e no menu da bandeja: nome, **ramal** e,
se quiser, a **tecla depois**, que o app digita 1 s depois de atenderem (conta como "porta aberta" no
histórico e respeita o "Desligar depois de abrir"). Clique no ícone da linha para trocá-lo
(telefone, escudo, cadeado ou carro). Os padrões são:

| Botão | Ramal | Tecla depois |
|---|---|---|
| Portaria | 00 | |
| Guarita | 90 | |
| Abrir porta | 00 | 1 |
| Abrir portão | 00 | 2 |

Durante qualquer chamada, o botão **Teclado** abre os números para discar à mão, e os botões **Abrir porta** /
**Abrir portão** do aviso digitam os códigos da seção abaixo (padrão `1` e `2`).

<p align="center"><img src="docs/chamada-teclado.png" width="380" alt="Teclado na chamada" /></p>

### Vídeo

O som vem pela chamada SIP; a imagem vem pelo **RTSP** do porteiro (precisa estar na mesma rede):

- **Porteiro Intelbras** (XPE … IP e outros da linha Dahua): IP, porta RTSP (554), canal (1), usuário e senha do porteiro.
- **Endereço RTSP**: o endereço completo do vídeo, para outros modelos.

Use **Testar** para conferir antes de salvar.

<p align="center"><img src="docs/configuracoes.png" width="520" alt="Configurações" /></p>

## Configurações

Ficam em `%AppData%\IntercomWin\config.json` (senhas criptografadas para o seu usuário do Windows).
O histórico fica em `historico.json`, o log em `log.txt` e as mensagens SIP em `sip.log` (sem senha; útil para o suporte da central), na mesma pasta (menu da bandeja → "Abrir pasta de dados").

| Opção | O que é |
|---|---|
| `modo` | `servidor` (ramal registrado) ou `direto` (porteiro liga para o IP) |
| `servidor`, `portaServidor` | Central SIP |
| `ramal`, `senha`, `usuarioAutenticacao` | Conta do ramal (usuário de autenticação só se for diferente do ramal) |
| `nomeExibicao` | Nome que aparece para quem recebe sua ligação |
| `portaLocal` | Porta SIP (UDP) deste computador, padrão 5060 |
| `atalhos` | Botões de atalho: lista de `{ nome, numero, digitos, icone }` (`icone` = `ligar`, `seguranca`, `porta` ou `portao`) |
| `codigoPorta1`, `codigoPorta2`, `nomePorta1`, `nomePorta2` | Códigos DTMF dos botões de abrir do aviso (padrão `1` e `2`) e os nomes |
| `metodoDtmf` | `rfc2833` ou `info` |
| `desligarAposAbrir` | Desliga sozinho depois de abrir |
| `videoTipo` | `nenhum`, `intelbras` ou `rtsp` (+ `videoEndereco`, `videoPorta`, `videoCanal`, `videoUsuario`, `videoSenha`, `videoUrl`) |
| `microfone`, `altoFalante` | Dispositivos (vazio = padrão do Windows) |
| `toque`, `volumeToque` | Campainha |
| `naoPerturbe` | Recusa as chamadas sem tocar |
| `historicoAberto` | "Últimas chamadas" aberto (`true`) ou recolhido na janela principal |
| `atualizarAutomaticamente` | Procura versão nova no GitHub ao abrir e a cada 6 h e instala sozinho (padrão `true`) |

### Atualização automática

Uns 20 segundos depois de abrir, e depois a cada 6 horas, o IntercomWin consulta a última [Release](https://github.com/jeansf/IntercomWin/releases) no GitHub. Se houver versão nova, ele avisa com uma notificação, baixa o MSI, confere o tamanho e o SHA-256 informados pelo GitHub e instala em silêncio. O app fecha e reabre já atualizado (a janela só volta se estava aberta). **Nunca durante uma chamada**: se houver ligação em andamento, ele espera e tenta de novo em 10 minutos.

- Para checar na hora: menu da bandeja › **Procurar atualizações**. A versão instalada aparece no topo do menu.
- Para desligar: Configurações › Geral › **Atualizar automaticamente** (ou o mesmo item no menu da bandeja).
- Só a cópia instalada pelo MSI se atualiza. Quem roda o IntercomWin compilado na própria máquina (`dist\`) só recebe o aviso de que há versão nova.
- O GitHub só deixa consultar as Releases sem login se o repositório for **público**.

## Problemas comuns

- **"Ramal ou senha recusados"**: confira ramal e senha na central; alguns servidores pedem um "usuário de autenticação" diferente do ramal.
- **Registra, mas o interfone não toca aqui**: o porteiro precisa chamar o ramal do computador (ou um grupo que o inclua). Libere o IntercomWin no Firewall do Windows se ele perguntar.
- **Toca, mas não há som**: confira microfone e alto-falante nas Configurações; o porteiro precisa falar G.711 (PCMU/PCMA), que é o padrão.
- **A porta não abre**: confira o código e tente o método SIP INFO.
- **"A porta 5060 já está em uso"** (modo direto): feche outro softphone ou mude a porta (aqui e no porteiro).

## Compilar

Precisa do [.NET SDK](https://dotnet.microsoft.com/download) 8 ou mais novo. Dois cliques em `COMPILAR.bat`
(gera e abre `dist\IntercomWin.exe`), ou:

```powershell
dotnet publish "src\IntercomWin.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "dist"
```

Instalador MSI: `powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 1.0.0` (gera `out\IntercomWin-1.0.0-x64.msi`).

## Licença

MIT. Feito por Jean Fernandes ([@jeansf](https://github.com/jeansf)).
SIP/RTP: [SIPSorcery](https://github.com/sipsorcery-org/sipsorcery). Áudio: [NAudio](https://github.com/naudio/NAudio). Vídeo: [LibVLC](https://www.videolan.org/vlc/libvlc.html).
