using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using SIPSorcery.Media;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace IntercomWin
{
    /// <summary>
    /// Modo escondido <c>IntercomWin.exe --teste-chamada &lt;saida.txt&gt;</c>: sobe o app no modo "direto" numa
    /// pasta de dados temporária e um porteiro simulado (SIPSorcery em 127.0.0.1) liga para ele. Confere:
    /// tocou, atendeu, áudio nos dois sentidos, código da porta por RFC 2833 e por SIP INFO, desligar,
    /// visitante desistindo (perdida) e segunda chamada durante uma chamada (ocupado). Grava chave=valor
    /// e, em &lt;saida&gt;.sip.log, as mensagens SIP (sem senha).
    /// </summary>
    internal static class SelfTest
    {
        const int AppPort = 15060, DoorPort = 15062;

        public static void Run(App app, string outFile)
        {
            Settings.FolderOverride = Path.Combine(Path.GetTempPath(), "IntercomWin-teste-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            App.Settings = new Settings
            {
                Mode = "direto",
                LocalPort = AppPort,
                DoorCode1 = "#21#",
                DoorCode2 = "*9",
                DtmfMethod = "rfc2833",
                HangupAfterOpen = false,
                Ring = false,
            };
            App.InitForTest(new Phone(app.Dispatcher) { TraceFile = outFile + ".sip.log" });
            app.HookPhone();
            app.Dispatcher.BeginInvoke(async () =>
            {
                var lines = new List<string>();
                try { await Scenario(lines); }
                catch (Exception ex) { lines.Add("excecao=" + ex.GetType().Name + ": " + ex.Message); Log.Error(ex); }
                try { File.WriteAllLines(outFile, lines); } catch { /* ignore */ }
                app.Quit();
            });
        }

        /// <summary>
        /// Modo <c>--teste-ligar &lt;numero&gt; &lt;saida.txt&gt;</c>: liga de verdade para um ramal usando a conta salva
        /// nas Configurações (outra porta local, histórico e log numa pasta temporária, campainha desligada).
        /// Grava o resultado e, em &lt;saida&gt;.sip.log, as mensagens SIP (sem o hash da senha). Desliga 4 s depois
        /// de atenderem. Pode rodar com o app aberto (registra um segundo contato do mesmo ramal por um instante).
        /// </summary>
        public static void RunDial(App app, string number, string outFile)
        {
            var s = Settings.Load(out _);
            Settings.FolderOverride = Path.Combine(Path.GetTempPath(), "IntercomWin-ligar-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            s.LocalPort = 15070;
            s.Ring = false;
            App.Settings = s;
            App.InitForTest(new Phone(app.Dispatcher) { TraceFile = outFile + ".sip.log" });
            app.HookPhone();
            app.Dispatcher.BeginInvoke(async () =>
            {
                var lines = new List<string>();
                try
                {
                    var phone = App.Phone;
                    try { File.Delete(phone.TraceFile!); } catch { /* ignore */ }
                    phone.Start(s);
                    bool online = await WaitFor(() => phone.Line == LineState.Online, 10000);
                    lines.Add("linha=" + phone.Line + " | " + phone.LineText);
                    if (online)
                    {
                        phone.Dial(number, "Teste", "");
                        bool answered = await WaitFor(() => phone.Call == CallState.Active || phone.Call == CallState.None, 45000)
                                        && phone.Call == CallState.Active;
                        lines.Add("atendeu=" + answered + " motivo=" + phone.LastEndReason);
                        if (answered)
                        {
                            await Task.Delay(4000);
                            lines.Add("audioRecebidoPacotes=" + phone.Speaker?.PacketsReceived + " audioEnviadoPacotes=" + phone.Mic?.PacketsSent);
                            phone.Hangup();
                            await WaitFor(() => phone.Call == CallState.None, 4000);
                        }
                        else if (phone.Call != CallState.None) phone.Hangup();
                    }
                    phone.Stop();
                    await Task.Delay(1500); // des-registro deste contato temporário
                }
                catch (Exception ex) { lines.Add("excecao=" + ex.GetType().Name + ": " + ex.Message); Log.Error(ex); }
                try { File.WriteAllLines(outFile, lines); } catch { /* ignore */ }
                app.Quit();
            });
        }

        static async Task Scenario(List<string> lines)
        {
            var phone = App.Phone;
            try { File.Delete(phone.TraceFile!); } catch { /* ignore */ }

            // ---------- 0) modo "servidor": registra como ramal num registrar falso (com desafio de senha)
            //            e recebe uma chamada no contato registrado
            await ServerScenario(phone, lines);

            phone.Start(App.Settings);
            lines.Add("linha=" + phone.Line + " | " + phone.LineText);
            if (phone.Line != LineState.Online) return;

            var doorTransport = new SIPTransport();
            doorTransport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(IPAddress.Loopback, DoorPort)));
            var infoSignals = new StringBuilder();
            var infoSeen = new HashSet<string>();
            doorTransport.SIPRequestInTraceEvent += (_, _, req) =>
            {
                if (req.Method != SIPMethodsEnum.INFO || req.Body == null) return;
                // o porteiro simulado não responde INFO, então chegam retransmissões: conta cada CSeq uma vez
                lock (infoSignals)
                {
                    if (!infoSeen.Add(req.Header.CallId + "/" + req.Header.CSeq)) return;
                    var m = System.Text.RegularExpressions.Regex.Match(req.Body, @"Signal=\s*(\S)");
                    if (m.Success) infoSignals.Append(m.Groups[1].Value);
                }
            };
            string dst = $"sip:100@127.0.0.1:{AppPort}";

            // ---------- 1) chamada normal: toca, atende, áudio, porta (RFC 2833 e INFO), desliga
            var (door, doorSink, keys) = NewDoor(doorTransport);
            var call = door.ua.Call(dst, "portaria", null, door.media);
            lines.Add("tocou=" + await WaitFor(() => phone.Call == CallState.Ringing, 5000));
            lines.Add("de=" + phone.Current?.Title);
            phone.Answer();
            bool answered = await WaitFor(() => phone.Call == CallState.Active, 5000);
            bool doorSawAnswer = await Task.WhenAny(call, Task.Delay(3000)) == call && call.Result;
            lines.Add("atendeu=" + (answered && doorSawAnswer));
            await Task.Delay(3000);
            lines.Add("audioRecebidoPacotes=" + phone.Speaker?.PacketsReceived);
            lines.Add("audioRecebidoPico=" + phone.Speaker?.PeakLevel);
            lines.Add("audioEnviadoPacotes=" + phone.Mic?.PacketsSent);
            lines.Add("porteiroRecebeuPacotes=" + doorSink.Packets);

            bool sent1 = await phone.OpenDoor(1);
            await Task.Delay(1500);
            lock (keys) lines.Add("dtmfRfc2833=" + sent1 + " recebido=" + keys);

            var info = App.Settings.Clone();
            info.DtmfMethod = "info";
            phone.UpdateOptions(info);
            bool sent2 = await phone.OpenDoor(2);
            await Task.Delay(1500);
            lock (infoSignals) lines.Add("dtmfInfo=" + sent2 + " recebido=" + infoSignals);
            phone.UpdateOptions(App.Settings);

            phone.Hangup();
            lines.Add("desligou=" + await WaitFor(() => !door.ua.IsCallActive, 4000));
            DisposeDoor(door);

            // ---------- 2) o visitante desiste antes de atender (CANCEL) → perdida
            await Task.Delay(500);
            var (door2, _, _) = NewDoor(doorTransport);
            _ = door2.ua.Call(dst, "portaria", null, door2.media);
            bool rang2 = await WaitFor(() => phone.Call == CallState.Ringing, 5000);
            await Task.Delay(800);
            door2.ua.Cancel();
            bool ended2 = await WaitFor(() => phone.Call == CallState.None, 5000);
            lines.Add("desistiu=" + (rang2 && ended2) + " historico=" + App.History.Items.FirstOrDefault()?.Kind);
            DisposeDoor(door2);

            // ---------- 3) segunda chamada durante uma chamada → ocupado
            await Task.Delay(500);
            var (door3, _, _) = NewDoor(doorTransport);
            var call3 = door3.ua.Call(dst, "portaria", null, door3.media);
            await WaitFor(() => phone.Call == CallState.Ringing, 5000);
            phone.Answer();
            await WaitFor(() => phone.Call == CallState.Active, 5000);
            var (door4, _, _) = NewDoor(doorTransport);
            var call4 = door4.ua.Call(dst, "portaria2", null, door4.media);
            bool finished4 = await Task.WhenAny(call4, Task.Delay(6000)) == call4;
            lines.Add("ocupado=" + (finished4 && !call4.Result) + " chamadaAtualContinua=" + (phone.Call == CallState.Active));
            phone.Hangup();
            await WaitFor(() => !door3.ua.IsCallActive, 4000);
            DisposeDoor(door3);
            DisposeDoor(door4);

            // ---------- 4) "não perturbe" → recusada sem tocar
            await Task.Delay(500);
            var dnd = App.Settings.Clone();
            dnd.DoNotDisturb = true;
            phone.UpdateOptions(dnd);
            var (door5, _, _) = NewDoor(doorTransport);
            var call5 = door5.ua.Call(dst, "portaria", null, door5.media);
            bool finished5 = await Task.WhenAny(call5, Task.Delay(6000)) == call5;
            await Task.Delay(300);
            lines.Add("naoPerturbe=" + (finished5 && !call5.Result) + " tocou=" + (phone.Call != CallState.None)
                + " historico=" + App.History.Items.FirstOrDefault()?.Kind);
            DisposeDoor(door5);
            phone.UpdateOptions(App.Settings);

            // ---------- 5) atalho "Abrir porta": o app liga para a portaria, ela atende e o app digita 1 sozinho;
            //               depois o atalho "Portaria" (sem tecla) e uma tecla manual pelo teclado da chamada
            await Task.Delay(500);
            var (porter, _, porterKeys) = NewDoor(doorTransport);
            porter.ua.OnIncomingCall += async (ua, req) =>
            {
                var uas = ua.AcceptCall(req);
                await Task.Delay(300);
                await ua.Answer(uas, porter.media);
            };
            string portaria = $"127.0.0.1:{DoorPort}";
            phone.Dial(portaria, "Abrir porta", "1");
            bool up = await WaitFor(() => phone.Call == CallState.Active, 5000);
            await WaitFor(() => phone.Current?.DoorOpened == true, 4000);
            await Task.Delay(600);
            lock (porterKeys) lines.Add("atalhoAbrir=" + up + " recebido=" + porterKeys + " abriu=" + (phone.Current?.DoorOpened == true));
            phone.Hangup();
            await WaitFor(() => phone.Call == CallState.None, 4000);
            var last = App.History.Items.FirstOrDefault();
            lines.Add("atalhoHistorico=" + last?.Kind + " nome=" + last?.Name + " abriuPorta=" + last?.DoorOpened);
            DisposeDoor(porter);

            await Task.Delay(500);
            var (porter2, _, porterKeys2) = NewDoor(doorTransport);
            porter2.ua.OnIncomingCall += async (ua, req) =>
            {
                var uas = ua.AcceptCall(req);
                await ua.Answer(uas, porter2.media);
            };
            phone.Dial(portaria, "Portaria", "");
            bool up2 = await WaitFor(() => phone.Call == CallState.Active, 5000);
            await Task.Delay(1500);
            lock (porterKeys2) lines.Add("atalhoLigar=" + up2 + " teclasSozinho=" + (porterKeys2.Length == 0));
            phone.SendKey('2');
            await Task.Delay(800);
            lock (porterKeys2) lines.Add("teclado=" + porterKeys2 + " abriu=" + (phone.Current?.DoorOpened == true));
            phone.Hangup();
            await WaitFor(() => phone.Call == CallState.None, 4000);
            DisposeDoor(porter2);

            lines.Add("historicoTotal="+ App.History.Items.Count + " (" + string.Join(",", App.History.Items.Select(r => r.Kind)) + ")");
            phone.Stop();
            await Task.Delay(300);
            doorTransport.Shutdown();
        }

        const int RegistrarPort = 15064;

        static async Task ServerScenario(Phone phone, List<string> lines)
        {
            var reg = new SIPTransport();
            reg.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(IPAddress.Loopback, RegistrarPort)));
            int challenges = 0;
            bool goodPassword = false;
            string? contact = null;
            string? inviteUri = null, inviteFrom = null;
            reg.SIPTransportRequestReceived += async (_, _, req) =>
            {
                if (req.Method == SIPMethodsEnum.INVITE)
                {
                    // ligação para um ramal curto ("00"): tem que chegar na central como 00@servidor
                    inviteUri ??= req.URI.ToString();
                    inviteFrom ??= req.Header.From.FromURI.ToString();
                    await reg.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.NotFound, null));
                    return;
                }
                if (req.Method != SIPMethodsEnum.REGISTER) return;
                var auth = req.Header.AuthenticationHeaders.FirstOrDefault();
                if (auth == null)
                {
                    challenges++;
                    var r401 = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Unauthorised, null);
                    r401.Header.AuthenticationHeaders.Add(new SIPAuthenticationHeader(SIPAuthorisationHeadersEnum.WWWAuthenticate, "teste", "nonce" + challenges));
                    await reg.SendResponseAsync(r401);
                    return;
                }
                var d = auth.SIPDigest;
                var expected = new SIPAuthorisationDigest(SIPAuthorisationHeadersEnum.Authorize, d.Realm, d.Username, "segredo", d.URI, d.Nonce, "REGISTER");
                goodPassword = d.Username == "1001" && expected.GetDigest() == d.Response;
                if (!goodPassword)
                {
                    await reg.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Forbidden, null));
                    return;
                }
                contact = req.Header.Contact.FirstOrDefault()?.ContactURI?.ToString();
                var ok = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);
                ok.Header.Contact = req.Header.Contact;
                ok.Header.Expires = 120;
                await reg.SendResponseAsync(ok);
            };

            var s = new Settings
            {
                Mode = "servidor",
                Server = "127.0.0.1",
                ServerPort = RegistrarPort,
                Extension = "1001",
                LocalPort = AppPort,
                Ring = false,
            };
            s.Password = "segredo";
            phone.Start(s);
            bool online = await WaitFor(() => phone.Line == LineState.Online, 8000);
            lines.Add("registro=" + online + " desafios=" + challenges + " senhaConferida=" + goodPassword + " | " + phone.LineText);

            // o "servidor" encaminha uma chamada para o contato registrado
            if (online && contact != null)
            {
                var (door, _, _) = NewDoor(reg);
                var call = door.ua.Call(contact, "portaria", null, door.media);
                bool rang = await WaitFor(() => phone.Call == CallState.Ringing, 5000);
                phone.Reject();
                bool rejected = await Task.WhenAny(call, Task.Delay(4000)) == call && !call.Result;
                lines.Add("chamadaPeloServidor=" + (rang && rejected) + " contato=" + contact);
                DisposeDoor(door);

                // ligar para o ramal "00" pela central (o bug era virar "sip:00", sem servidor)
                await Task.Delay(300);
                phone.Dial("00", "Portaria", "");
                await WaitFor(() => inviteUri != null, 6000);
                await WaitFor(() => phone.Call == CallState.None, 6000);
                lines.Add("ligarRamalCurto=" + (inviteUri == $"sip:00@127.0.0.1:{RegistrarPort}" && inviteFrom == $"sip:1001@127.0.0.1:{RegistrarPort}")
                    + " uri=" + inviteUri + " from=" + inviteFrom);
            }

            // senha errada → mensagem clara
            var bad = s.Clone();
            bad.Password = "errada";
            phone.Start(bad);
            await WaitFor(() => phone.Line == LineState.Error, 8000);
            lines.Add("senhaErrada=" + (phone.Line == LineState.Error) + " | " + phone.LineText);

            phone.Stop();
            await Task.Delay(800); // deixa o "des-registro" e o transporte antigo fecharem (mesma porta local)
            reg.Shutdown();
            App.History.Clear();
        }

        sealed record Door(SIPUserAgent ua, VoIPMediaSession media);

        static (Door door, CountingSink sink, StringBuilder keys) NewDoor(SIPTransport transport)
        {
            var sink = new CountingSink();
            var source = new AudioExtrasSource(new AudioEncoder(), new AudioSourceOptions { AudioSource = AudioSourcesEnum.SineWave });
            var media = new VoIPMediaSession(new MediaEndPoints { AudioSource = source, AudioSink = sink });
            media.AcceptRtpFromAny = true;
            var ua = new SIPUserAgent(transport, null);
            var keys = new StringBuilder();
            ua.OnDtmfTone += (key, _) => { lock (keys) keys.Append(KeyChar(key)); };
            return (new Door(ua, media), sink, keys);
        }

        static void DisposeDoor(Door d)
        {
            try { d.media.Close("fim"); } catch { /* ignore */ }
            try { d.ua.Dispose(); } catch { /* ignore */ }
        }

        static char KeyChar(byte key) => key switch
        {
            <= 9 => (char)('0' + key),
            10 => '*',
            11 => '#',
            >= 12 and <= 15 => (char)('A' + key - 12),
            _ => '?'
        };

        static async Task<bool> WaitFor(Func<bool> cond, int ms)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until)
            {
                if (cond()) return true;
                await Task.Delay(50);
            }
            return cond();
        }

        /// <summary>Alto-falante falso do porteiro simulado: só conta os pacotes.</summary>
        sealed class CountingSink : IAudioSink
        {
            public int Packets;
            List<AudioFormat> _formats = AudioDevices.Formats.ToList();
            public event SourceErrorDelegate? OnAudioSinkError { add { } remove { } }
            public List<AudioFormat> GetAudioSinkFormats() => _formats;
            public void SetAudioSinkFormat(AudioFormat audioFormat) { }
            public void GotAudioRtp(IPEndPoint remoteEndPoint, uint ssrc, uint seqnum, uint timestamp, int payloadID, bool marker, byte[] payload)
                => System.Threading.Interlocked.Increment(ref Packets);
            public void GotEncodedMediaFrame(EncodedAudioFrame frame) => System.Threading.Interlocked.Increment(ref Packets);
            public void RestrictFormats(Func<AudioFormat, bool> filter) => _formats = _formats.Where(filter).ToList();
            public Task PauseAudioSink() => Task.CompletedTask;
            public Task ResumeAudioSink() => Task.CompletedTask;
            public Task StartAudioSink() => Task.CompletedTask;
            public Task CloseAudioSink() => Task.CompletedTask;
        }
    }
}
