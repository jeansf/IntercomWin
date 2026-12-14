using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using SIPSorcery.Media;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace IntercomWin
{
    /// <summary>Estado da linha (registro no servidor ou escuta direta).</summary>
    internal enum LineState { Off, Connecting, Online, Error }

    /// <summary>Estado da chamada atual.</summary>
    internal enum CallState { None, Ringing, Calling, Active }

    /// <summary>Quem está ligando / para quem ligamos.</summary>
    internal sealed class CallInfo
    {
        public bool Incoming { get; init; }
        public string Name { get; init; } = "";
        public string Number { get; init; } = "";
        public DateTime StartedAt { get; } = DateTime.Now;
        public DateTime? AnsweredAt { get; set; }
        public bool DoorOpened { get; set; }
        /// <summary>Código que o atalho digita sozinho quando atendem (vazio = nenhum).</summary>
        public string AutoDigits { get; init; } = "";
        public string Title => Name.Length > 0 ? Name : Number.Length > 0 ? Number : "Interfone";
    }

    /// <summary>
    /// O "telefone": transporte SIP (UDP), registro como ramal (modo "servidor") ou escuta direta na porta
    /// (modo "direto", o porteiro liga para o IP do computador) e uma chamada por vez.
    /// Use só na thread da interface; os eventos do SIPSorcery chegam em outras threads e são repassados
    /// ao Dispatcher. <see cref="_gen"/> invalida callbacks de um transporte antigo (depois de salvar as configurações).
    /// </summary>
    internal sealed class Phone : IDisposable
    {
        const int RingTimeoutSeconds = 60;

        readonly Dispatcher _ui;
        Settings _s = new();
        int _gen;
        SIPTransport? _transport;
        SIPRegistrationUserAgent? _reg;
        SIPUserAgent? _ua;
        SIPServerUserAgent? _uas;
        VoIPMediaSession? _media;
        MicSource? _mic;
        SpeakerSink? _spk;
        readonly DispatcherTimer _ringTimeout;
        int _busy; // 1 = tem chamada (lido nas threads do SIP para responder "ocupado")
        string? _callId; // Call-ID da chamada recebida atual (retransmissão do INVITE dela não é "ocupado")
        bool _muted;
        Task? _closing; // linha anterior fechando (ver Stop)

        public LineState Line { get; private set; } = LineState.Off;
        public string LineText { get; private set; } = "Desligado";
        public CallState Call { get; private set; } = CallState.None;
        public CallInfo? Current { get; private set; }
        /// <summary>Texto curto do motivo do fim da última chamada (ex.: "Ocupado").</summary>
        public string LastEndReason { get; private set; } = "";

        /// <summary>Mudou <see cref="Line"/>/<see cref="LineText"/>.</summary>
        public event Action? LineChanged;
        /// <summary>Mudou <see cref="Call"/> (tocando, atendida…).</summary>
        public event Action? CallChanged;
        /// <summary>Uma chamada terminou (para o histórico).</summary>
        public event Action<CallRecord>? CallFinished;

        /// <summary>Se definido, grava as mensagens SIP nesse arquivo (modo --teste-chamada; não tem senha em texto).</summary>
        public string? TraceFile { get; set; }

        /// <summary>Microfone e alto-falante da chamada atual (diagnóstico).</summary>
        public MicSource? Mic => _mic;
        public SpeakerSink? Speaker => _spk;

        public Phone(Dispatcher ui)
        {
            _ui = ui;
            _ringTimeout = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromSeconds(RingTimeoutSeconds) };
            _ringTimeout.Tick += (_, _) =>
            {
                _ringTimeout.Stop();
                if (Call != CallState.Ringing) return;
                try { _uas?.Reject(SIPResponseStatusCodesEnum.TemporarilyUnavailable, "Sem resposta"); } catch (Exception ex) { Log.Error(ex); }
                Finish("perdida", "Ninguém atendeu");
            };
        }

        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                if (_mic != null) _mic.Muted = value;
                CallChanged?.Invoke();
            }
        }

        // ================================================================== linha

        /// <summary>(Re)liga a linha com a configuração dada. Derruba a chamada em andamento.</summary>
        public void Start(Settings settings)
        {
            Stop();
            _s = settings.Clone();
            int gen = ++_gen;
            if (!_s.IsConfigured)
            {
                SetLine(LineState.Off, "Não configurado: abra as Configurações");
                return;
            }

            // a linha anterior pode ainda estar fechando (des-registro) e segurando a porta: espera um pouco
            try { _closing?.Wait(1500); } catch { /* ignore */ }
            _closing = null;

            var transport = new SIPTransport();
            Trace(transport, TraceFile ?? DefaultTraceFile);
            int port = _s.LocalPort;
            try
            {
                transport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(IPAddress.Any, port)));
            }
            catch (Exception bindError) when (bindError is SocketException || bindError is ApplicationException)
            {
                if (_s.Mode == "direto")
                {
                    transport.Shutdown();
                    SetLine(LineState.Error, $"A porta {port} já está em uso por outro programa (outro softphone?)");
                    return;
                }
                // registrado num servidor a porta local tanto faz: pega uma livre
                Log.Info($"Porta SIP {port} ocupada; usando uma porta livre");
                transport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(IPAddress.Any, 0)));
            }
            _transport = transport;
            // Ocupado: com uma chamada em andamento o SIPUserAgent ignora INVITE novo (nem responde), e o
            // porteiro ficaria chamando até desistir. Aqui, no transporte, responde 486 na hora.
            transport.SIPTransportRequestReceived += (_, _, req) =>
            {
                // "Qualify" do Asterisk/Issabel: a central manda OPTIONS de tempos em tempos. Sem resposta, ela
                // marca o ramal como inalcançável e deixa de entregar as chamadas.
                if (req.Method == SIPMethodsEnum.OPTIONS)
                {
                    try
                    {
                        var ok = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);
                        ok.Header.Allow = "ACK, BYE, CANCEL, INFO, INVITE, NOTIFY, OPTIONS";
                        _ = transport.SendResponseAsync(ok);
                    }
                    catch (Exception ex) { Log.Error(ex); }
                    return Task.CompletedTask;
                }
                if (gen == _gen && req.Method == SIPMethodsEnum.INVITE && string.IsNullOrEmpty(req.Header.To?.ToTag)
                    && Volatile.Read(ref _busy) == 1 && req.Header.CallId != Volatile.Read(ref _callId))
                {
                    try { _ = transport.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.BusyHere, null)); }
                    catch (Exception ex) { Log.Error(ex); }
                }
                return Task.CompletedTask;
            };
            NewUserAgent();

            if (_s.Mode == "direto")
            {
                var ips = LocalAddresses();
                string where = ips.Count == 0 ? "este computador" : string.Join(" ou ", ips);
                SetLine(LineState.Online, $"Pronto, sem servidor: o porteiro deve ligar para {where}" + (port != 5060 ? ":" + port : ""));
                return;
            }

            string registrar = _s.Server + (_s.ServerPort != 5060 ? ":" + _s.ServerPort : "");
            SIPRegistrationUserAgent reg;
            if (_s.AuthUser.Length == 0 || _s.AuthUser == _s.Extension)
            {
                reg = new SIPRegistrationUserAgent(transport, _s.Extension, _s.Password, registrar, _s.RegisterExpiry,
                    maxRegistrationAttemptTimeout: 15, registerFailureRetryInterval: 30, maxRegisterAttempts: int.MaxValue,
                    exitOnUnequivocalFailure: false);
            }
            else
            {
                var aor = SIPURI.ParseSIPURIRelaxed(_s.Extension + "@" + registrar);
                var contact = new SIPURI(SIPSchemesEnum.sip, IPAddress.Any, 0) { User = _s.Extension };
                reg = new SIPRegistrationUserAgent(transport, null, aor, _s.AuthUser, _s.Password, null, registrar, contact,
                    _s.RegisterExpiry, null, maxRegistrationAttemptTimeout: 15, registerFailureRetryInterval: 30,
                    maxRegisterAttempts: int.MaxValue, exitOnUnequivocalFailure: false);
            }
            reg.UserAgent = "IntercomWin";
            reg.UserDisplayName = _s.DisplayName;
            reg.RegistrationSuccessful += (_, _) => OnUi(gen, () =>
                SetLine(LineState.Online, $"Ramal {_s.Extension} registrado em {_s.Server}"));
            reg.RegistrationFailed += (_, resp, msg) => OnUi(gen, () =>
                SetLine(LineState.Error, DescribeRegisterFailure(resp, msg)));
            reg.RegistrationTemporaryFailure += (_, resp, msg) => OnUi(gen, () =>
                SetLine(LineState.Error, DescribeRegisterFailure(resp, msg) + " (tentando de novo)"));
            _reg = reg;
            SetLine(LineState.Connecting, $"Conectando ao servidor {_s.Server}…");
            reg.Start();
        }

        /// <summary>Troca as opções que não mexem no registro (códigos da porta, não perturbe, som), sem derrubar a linha.</summary>
        public void UpdateOptions(Settings settings) => _s = settings.Clone();

        static string DescribeRegisterFailure(SIPResponse? resp, string? msg)
        {
            if (resp != null)
            {
                int code = resp.StatusCode;
                if (code is 401 or 403 or 407) return "Ramal ou senha recusados pelo servidor";
                if (code == 404) return "O servidor não conhece esse ramal";
                return $"O servidor recusou o registro ({code} {resp.ReasonPhrase})";
            }
            if (!string.IsNullOrWhiteSpace(msg) && msg.Contains("timed out", StringComparison.OrdinalIgnoreCase))
                return "O servidor não respondeu";
            return "Sem resposta do servidor";
        }

        /// <summary>Desliga tudo (chamada, registro, transporte).</summary>
        public void Stop()
        {
            _gen++;
            if (Call != CallState.None) EndCallNow("Linha reiniciada");
            var reg = _reg; _reg = null;
            var ua = _ua; _ua = null;
            var tr = _transport; _transport = null;
            if (reg != null || ua != null || tr != null)
            {
                // fora da thread da interface: o "des-registro" espera resposta do servidor.
                // O próximo Start espera esta tarefa (_closing) antes de abrir a mesma porta.
                _closing = Task.Run(() =>
                {
                    try { reg?.Stop(); } catch (Exception ex) { Log.Error(ex); }
                    try { ua?.Dispose(); } catch { /* ignore */ }
                    try { Thread.Sleep(reg != null ? 400 : 0); tr?.Shutdown(); } catch { /* ignore */ }
                });
            }
            SetLine(LineState.Off, "Desligado");
        }

        void SetLine(LineState state, string text)
        {
            if (Line == state && LineText == text) return;
            Line = state;
            LineText = text;
            Log.Info("Linha: " + text);
            LineChanged?.Invoke();
        }

        /// <summary>Roda na thread da interface, se ainda for a mesma linha.</summary>
        void OnUi(int gen, Action a)
        {
            _ui.BeginInvoke(() =>
            {
                if (gen != _gen) return;
                try { a(); } catch (Exception ex) { Log.Error(ex); }
            });
        }

        /// <summary>
        /// Um agente SIP por chamada: quando a chamada termina ele é descartado e entra um novo (assim pedidos
        /// atrasados da chamada velha, como BYE repetido, não se misturam com a próxima).
        /// </summary>
        void NewUserAgent()
        {
            var transport = _transport;
            if (transport == null) return;
            int gen = _gen;
            var ua = new SIPUserAgent(transport, null);
            ua.OnIncomingCall += (u, req) => OnIncomingCall(gen, u, req);
            ua.ServerCallCancelled += (_, _) => OnUi(gen, () =>
            {
                if (ua == _ua && Call == CallState.Ringing) Finish("perdida", "O visitante desistiu");
            });
            ua.OnCallHungup += _ => OnUi(gen, () =>
            {
                if (ua == _ua && Call != CallState.None) Finish(Current?.Incoming == false ? "feita" : "recebida", "Desligada pelo outro lado");
            });
            ua.ClientCallFailed += (_, error, resp) => OnUi(gen, () =>
            {
                if (ua != _ua || Call != CallState.Calling) return;
                string why = resp?.StatusCode switch
                {
                    486 or 600 => "Ocupado",
                    404 => "Número não encontrado",
                    408 or 480 => "Não atendeu",
                    603 => "Recusou a chamada",
                    _ => string.IsNullOrWhiteSpace(error) ? "A chamada falhou" : "A chamada falhou: " + error
                };
                Finish("feita", why);
            });
            _ua = ua;
        }

        /// <summary>INVITE novo (thread do SIPSorcery).</summary>
        void OnIncomingCall(int gen, SIPUserAgent ua, SIPRequest req)
        {
            if (gen != _gen || ua != _ua) return;
            string name = req.Header.From?.FromName?.Trim('"', ' ') ?? "";
            string number = req.Header.From?.FromURI?.User ?? req.Header.From?.FromURI?.Host ?? "";

            // ocupado: o 486 já foi respondido no transporte (ver Start)
            if (Volatile.Read(ref _busy) == 1) return;
            if (_s.DoNotDisturb)
            {
                // "não perturbe": recusa sem criar diálogo (este agente continua livre)
                try { _ = _transport?.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Decline, null)); }
                catch (Exception ex) { Log.Error(ex); }
                OnUi(gen, () => CallFinished?.Invoke(new CallRecord { Kind = "recusada", Name = name, Number = number }));
                return;
            }
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
            Volatile.Write(ref _callId, req.Header.CallId);

            SIPServerUserAgent uas;
            try
            {
                uas = ua.AcceptCall(req);
                uas.Progress(SIPResponseStatusCodesEnum.Ringing, null, null, null, null);
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                Volatile.Write(ref _callId, null);
                Interlocked.Exchange(ref _busy, 0);
                return;
            }
            OnUi(gen, () =>
            {
                _uas = uas;
                Current = new CallInfo { Incoming = true, Name = name, Number = number };
                LastEndReason = "";
                Log.Info($"Chamada recebida de {Current.Title}");
                Call = CallState.Ringing;
                _ringTimeout.Stop();
                _ringTimeout.Start();
                CallChanged?.Invoke();
            });
        }

        // ================================================================== chamada

        VoIPMediaSession CreateMedia()
        {
            _mic = new MicSource(AudioDevices.MicNumber(_s.Microphone)) { Muted = _muted = false };
            _spk = new SpeakerSink(AudioDevices.SpeakerNumber(_s.Speaker));
            var media = new VoIPMediaSession(new MediaEndPoints { AudioSource = _mic, AudioSink = _spk });
            // porteiros atrás de NAT às vezes mandam o RTP de outra porta que a anunciada
            media.AcceptRtpFromAny = true;
            _media = media;
            return media;
        }

        /// <summary>Atende a chamada que está tocando.</summary>
        public async void Answer()
        {
            if (Call != CallState.Ringing || _uas == null || _ua == null) return;
            _ringTimeout.Stop();
            var ua = _ua;
            var uas = _uas;
            var media = CreateMedia();
            bool ok;
            try { ok = await ua.Answer(uas, media); }
            catch (Exception ex) { Log.Error(ex); ok = false; }
            if (ua != _ua || Call != CallState.Ringing) return; // desligaram enquanto atendia
            if (!ok)
            {
                Finish("perdida", "Não foi possível atender (o porteiro desistiu?)");
                return;
            }
            Current!.AnsweredAt = DateTime.Now;
            Call = CallState.Active;
            Log.Info("Chamada atendida");
            CallChanged?.Invoke();
        }

        /// <summary>Recusa a chamada que está tocando.</summary>
        public void Reject()
        {
            if (Call != CallState.Ringing) return;
            try { _uas?.Reject(SIPResponseStatusCodesEnum.BusyHere, "Recusada"); } catch (Exception ex) { Log.Error(ex); }
            Finish("recusada", "Recusada");
        }

        /// <summary>Desliga (ou cancela/recusa, conforme o estado).</summary>
        public void Hangup()
        {
            switch (Call)
            {
                case CallState.Ringing: Reject(); break;
                case CallState.Calling:
                    try { _ua?.Cancel(); } catch (Exception ex) { Log.Error(ex); }
                    Finish("feita", "Cancelada");
                    break;
                case CallState.Active:
                    try { _ua?.Hangup(); } catch (Exception ex) { Log.Error(ex); }
                    Finish(Current?.Incoming == false ? "feita" : "recebida", "Desligada");
                    break;
            }
        }

        /// <summary>
        /// Liga para um ramal/endereço: "201" (ramal no servidor), "192.168.0.50" (porteiro por IP)
        /// ou "sip:...". Usado no "Chamar porteiro" para ver/falar com a rua sem ninguém ter tocado.
        /// </summary>
        /// <param name="label">Nome para mostrar no aviso (ex.: "Portaria"). Vazio = o próprio número.</param>
        /// <param name="digitsAfterAnswer">
        /// Código digitado (DTMF) assim que atendem, como quem liga 00 e disca 1 para abrir a porta.
        /// Conta como "abriu a porta" e respeita o "desligar depois de abrir".
        /// </param>
        public async void Dial(string target, string label = "", string digitsAfterAnswer = "")
        {
            target = (target ?? "").Trim();
            if (target.Length == 0 || Call != CallState.None || _ua == null || Line == LineState.Off) return;
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;

            var ua = _ua;
            Current = new CallInfo { Incoming = false, Number = target, Name = (label ?? "").Trim(), AutoDigits = Settings.CleanDtmf(digitsAfterAnswer) };
            LastEndReason = "";
            Call = CallState.Calling;
            CallChanged?.Invoke();
            string dst = await BuildDestinationAsync(target);
            if (ua != _ua || Call != CallState.Calling) return; // cancelou enquanto resolvia o nome
            Log.Info("Ligando para " + dst);
            var media = CreateMedia();
            bool ok;
            try { ok = await ua.Call(BuildCallDescriptor(dst), media, 45); }
            catch (Exception ex) { Log.Error(ex); ok = false; }
            if (ua != _ua || Call != CallState.Calling) return;
            if (!ok)
            {
                Finish("feita", LastEndReason.Length > 0 ? LastEndReason : "A chamada não completou");
                return;
            }
            var call = Current;
            call.AnsweredAt = DateTime.Now;
            Call = CallState.Active;
            CallChanged?.Invoke();
            if (call.AutoDigits.Length > 0)
            {
                // Espera o áudio firmar: tecla mandada no primeiro instante às vezes se perde.
                await Task.Delay(AutoDigitsDelayMs);
                if (ua == _ua && Current == call && Call == CallState.Active)
                    await SendCode(call.AutoDigits, "atalho " + call.Title);
            }
        }

        /// <summary>Espera entre atender e digitar o código do atalho.</summary>
        public static int AutoDigitsDelayMs { get; set; } = 1000;

        /// <summary>
        /// Descreve a chamada de saída. Não use o <c>SIPUserAgent.Call(dst, usuário, senha, ...)</c>: ele manda
        /// <c>From: sip:thisis@anonymous.invalid</c>, e centrais (ex.: Issabel na nuvem) descartam a chamada
        /// sem responder. Aqui o From é o próprio ramal no domínio do servidor, igual ao do registro.
        /// </summary>
        SIPCallDescriptor BuildCallDescriptor(string dst)
        {
            string ext = _s.Extension.Length > 0 ? _s.Extension : "intercomwin";
            string domain;
            if (_s.Mode == "servidor" && _s.Server.Length > 0)
                domain = _s.Server + (_s.ServerPort != 5060 ? ":" + _s.ServerPort : "");
            else
                domain = LocalAddresses().FirstOrDefault() ?? "127.0.0.1";
            var fromUri = SIPURI.ParseSIPURIRelaxed($"sip:{ext}@{domain}");
            var from = new SIPFromHeader(_s.DisplayName.Length > 0 ? _s.DisplayName : null, fromUri, null).ToString();
            string authUser = _s.AuthUser.Length > 0 ? _s.AuthUser : ext;
            return new SIPCallDescriptor(authUser, _s.Password, dst, from, dst, null, null, null,
                SIPCallDirection.Out, SIPSorcery.Net.SDP.SDP_MIME_CONTENTTYPE, null, null);
        }

        /// <summary>
        /// Como <see cref="BuildDestination"/>, mas troca o nome do servidor pelo IP (registro A).
        /// Para "sip:71@central.exemplo.com.br" (sem porta) o SIPSorcery tenta NAPTR/SRV e, em algumas redes,
        /// essa consulta trava: o INVITE nunca sai e a chamada termina em TimedOut depois de ~40 s.
        /// O From continua com o domínio (é ele que a central usa para achar a conta).
        /// </summary>
        async Task<string> BuildDestinationAsync(string target)
        {
            string dst = BuildDestination(target);
            if (_s.Mode != "servidor" || _s.Server.Length == 0 || IPAddress.TryParse(_s.Server, out _)) return dst;
            string prefix = $"sip:{target}@{_s.Server}";
            if (!dst.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return dst; // "sip:..." ou IP digitado
            try
            {
                var lookup = Dns.GetHostAddressesAsync(_s.Server);
                if (await Task.WhenAny(lookup, Task.Delay(4000)) == lookup)
                {
                    var ip = lookup.Result.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                             ?? lookup.Result.FirstOrDefault();
                    if (ip != null)
                        return $"sip:{target}@{(ip.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + ip + "]" : ip.ToString())}:{_s.ServerPort}";
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            return dst.Contains(":" + _s.ServerPort) ? dst : dst + ":" + _s.ServerPort; // com porta: sem SRV
        }

        string BuildDestination(string target)
        {
            if (target.StartsWith("sip:", StringComparison.OrdinalIgnoreCase)) return target;
            if (target.Contains('@')) return "sip:" + target;
            // cuidado: IPAddress.TryParse("71") aceita (vira 0.0.0.71), então ramal curto não pode passar por aqui
            bool looksLikeHost = target.Contains('.') || (target.Count(c => c == ':') > 1 && IPAddress.TryParse(target, out _));
            if (_s.Mode == "direto" || looksLikeHost) return "sip:" + target;
            return $"sip:{target}@{_s.Server}" + (_s.ServerPort != 5060 ? ":" + _s.ServerPort : "");
        }

        /// <summary>
        /// Manda o código de abertura da fechadura (1 ou 2) por DTMF durante a chamada.
        /// Devolve false se não há chamada ou o código não foi configurado.
        /// </summary>
        public Task<bool> OpenDoor(int which)
            => SendCode(which == 2 ? _s.DoorCode2 : _s.DoorCode1, "porta " + which);

        /// <summary>
        /// Digita um código de abertura (DTMF) na chamada ativa, toca o bip e, se configurado, desliga depois.
        /// </summary>
        async Task<bool> SendCode(string code, string what)
        {
            if (code.Length == 0 || Call != CallState.Active || _ua == null) return false;
            var ua = _ua;
            var call = Current;
            if (!await SendDigits(ua, code)) return false;
            Log.Info($"Código enviado: {what} ({_s.DtmfMethod})");
            if (call != null) call.DoorOpened = true;
            Ringer.Beep(AudioDevices.SpeakerNumber(_s.Speaker), 60);
            CallChanged?.Invoke();
            if (_s.HangupAfterOpen)
            {
                await Task.Delay(2500); // dá tempo da fechadura acionar e do visitante ouvir
                if (ua == _ua && Current == call && Call == CallState.Active) Hangup();
            }
            return true;
        }

        /// <summary>Teclado da chamada: digita uma tecla (0-9, *, #) sem contar como abrir a porta.</summary>
        public async void SendKey(char key)
        {
            if (Call != CallState.Active || _ua == null) return;
            string k = Settings.CleanDtmf(key.ToString());
            if (k.Length == 0) return;
            await SendDigits(_ua, k);
        }

        async Task<bool> SendDigits(SIPUserAgent ua, string code)
        {
            try
            {
                foreach (char ch in code)
                {
                    if (ua != _ua) return false;
                    if (_s.DtmfMethod == "info") SendInfoDtmf(ua, ch);
                    else await ua.SendDtmf(DtmfKey(ch));
                    await Task.Delay(_s.DtmfMethod == "info" ? 250 : 120);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                return false;
            }
        }

        /// <summary>Tecla DTMF no formato do RFC 2833: 0-9, * = 10, # = 11, A-D = 12-15.</summary>
        static byte DtmfKey(char ch) => ch switch
        {
            >= '0' and <= '9' => (byte)(ch - '0'),
            '*' => 10,
            '#' => 11,
            >= 'A' and <= 'D' => (byte)(12 + ch - 'A'),
            _ => 0
        };

        void SendInfoDtmf(SIPUserAgent ua, char ch)
        {
            var dialogue = ua.Dialogue;
            var transport = _transport;
            if (dialogue == null || transport == null) return;
            var req = dialogue.GetInDialogRequest(SIPMethodsEnum.INFO);
            string body = $"Signal={ch}\r\nDuration=160\r\n";
            req.Header.ContentType = "application/dtmf-relay";
            req.Body = body;
            req.Header.ContentLength = Encoding.UTF8.GetByteCount(body);
            new SIPNonInviteTransaction(transport, req, null).SendRequest();
        }

        /// <summary>Encerra a chamada local: solta o áudio, registra no histórico e prepara para a próxima.</summary>
        void Finish(string kind, string reason)
        {
            if (Call == CallState.None) return;
            _ringTimeout.Stop();
            var info = Current;
            LastEndReason = reason;
            Log.Info("Chamada encerrada: " + reason);
            CloseMedia();
            _uas = null;
            Call = CallState.None;
            Current = null;
            Volatile.Write(ref _callId, null);
            Interlocked.Exchange(ref _busy, 0);

            // agente novo para a próxima chamada; o velho é descartado fora da thread da interface
            var old = _ua;
            _ua = null;
            if (old != null) Task.Run(() => { try { old.Dispose(); } catch { /* ignore */ } });
            NewUserAgent();

            CallChanged?.Invoke();
            if (info != null)
            {
                int secs = info.AnsweredAt is DateTime a ? (int)Math.Round((DateTime.Now - a).TotalSeconds) : 0;
                if (kind == "recebida" && info.AnsweredAt == null) kind = "perdida";
                CallFinished?.Invoke(new CallRecord
                {
                    When = info.StartedAt,
                    Kind = kind,
                    Name = info.Name,
                    Number = info.Number,
                    Seconds = secs,
                    DoorOpened = info.DoorOpened
                });
            }
        }

        /// <summary>Derruba a chamada sem esperar (ao reiniciar a linha ou fechar o app).</summary>
        void EndCallNow(string reason)
        {
            try
            {
                if (Call == CallState.Ringing) _uas?.Reject(SIPResponseStatusCodesEnum.TemporarilyUnavailable, null);
                else if (Call == CallState.Calling) _ua?.Cancel();
                else if (Call == CallState.Active) _ua?.Hangup();
            }
            catch (Exception ex) { Log.Error(ex); }
            Finish(Current?.Incoming == false ? "feita" : "recebida", reason);
        }

        void CloseMedia()
        {
            var media = _media; _media = null;
            var mic = _mic; _mic = null;
            var spk = _spk; _spk = null;
            Task.Run(() =>
            {
                try { media?.Close("fim"); } catch { /* ignore */ }
                try { mic?.Dispose(); } catch { /* ignore */ }
                try { spk?.Dispose(); } catch { /* ignore */ }
            });
        }

        // ================================================================== utilitários

        /// <summary>IPv4 deste computador nas redes ativas (para dizer ao usuário onde o porteiro deve ligar).</summary>
        public static List<string> LocalAddresses()
        {
            var list = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var props = ni.GetIPProperties();
                    if (props.GatewayAddresses.Count == 0) continue; // ignora adaptadores virtuais sem rota
                    foreach (var ua in props.UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) list.Add(ua.Address.ToString());
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            return list.Distinct().ToList();
        }

        /// <summary>Log SIP do dia a dia: <c>sip.log</c> na pasta de dados (o anterior vira <c>sip.old.log</c> aos 2 MB).</summary>
        public static string DefaultTraceFile => System.IO.Path.Combine(Settings.Folder, "sip.log");

        static readonly System.Text.RegularExpressions.Regex DigestResponse =
            new(@"\b(response|cnonce)=""?[^"",\s]*""?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static void Trace(SIPTransport t, string file)
        {
            var gate = new object();
            void W(string dir, SIPEndPoint a, SIPEndPoint b, object msg)
            {
                try
                {
                    // o hash da senha (response=) não vai para o arquivo
                    string text = DigestResponse.Replace(msg?.ToString() ?? "", "$1=\"***\"");
                    lock (gate)
                    {
                        var fi = new System.IO.FileInfo(file);
                        if (fi.Exists && fi.Length > 2_000_000)
                            System.IO.File.Move(file, System.IO.Path.ChangeExtension(file, ".old.log"), true);
                        System.IO.File.AppendAllText(file, $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {dir} {a} <-> {b}\r\n{text}\r\n");
                    }
                }
                catch { /* ignore */ }
            }
            t.SIPRequestInTraceEvent += (l, r, req) => W("recebido", l, r, req);
            t.SIPRequestOutTraceEvent += (l, r, req) => W("enviado", l, r, req);
            t.SIPResponseInTraceEvent += (l, r, resp) => W("recebido", l, r, resp);
            t.SIPResponseOutTraceEvent += (l, r, resp) => W("enviado", l, r, resp);
        }

        /// <summary>Modo --captura: finge um estado (sem rede).</summary>
        internal void SetDemo(LineState line, string text, CallState call, CallInfo? info)
        {
            Line = line;
            LineText = text;
            Call = call;
            Current = info;
            LineChanged?.Invoke();
            CallChanged?.Invoke();
        }

        public void Dispose() => Stop();
    }
}
