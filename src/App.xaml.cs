using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace IntercomWin
{
    public partial class App : Application
    {
        const string MutexName = "IntercomWin.SingleInstance";
        const string ShowEventName = "IntercomWin.Abrir";

        Mutex? _mutex;
        bool _ownsMutex;
        EventWaitHandle? _showEvent;
        TrayIcon? _tray;
        MainWindow? _main;
        SettingsWindow? _settings;
        CallWindow? _call;
        Updater? _updater;
        readonly Ringer _ringer = new();
        CallState _lastCall = CallState.None;

        /// <summary>Configuração atual (só mexer na thread da interface).</summary>
        internal static Settings Settings { get; set; } = new();
        internal static CallHistory History { get; private set; } = new();
        internal static Phone Phone { get; private set; } = null!;

        /// <summary>Modos --teste-chamada e --captura: telefone e histórico sem a inicialização normal.</summary>
        internal static void InitForTest(Phone phone)
        {
            History = CallHistory.Load();
            Phone = phone;
        }

        /// <summary>As configurações mudaram (já salvas e a linha reiniciada).</summary>
        internal event Action? SettingsChanged;

        internal bool IsQuitting { get; private set; }

        internal static new App Current => (App)Application.Current;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += (_, args) =>
            {
                Log.Error(args.Exception);
                args.Handled = true;
            };

            // --captura <pasta>: prints da documentação com dados de exemplo (sem rede), depois fecha
            int cap = Array.FindIndex(e.Args, a => a.Equals("--captura", StringComparison.OrdinalIgnoreCase));
            if (cap >= 0 && cap + 1 < e.Args.Length)
            {
                DemoCapture.Run(this, e.Args[cap + 1]);
                return;
            }
            // --teste-chamada <saida.txt>: um porteiro simulado liga para o app (127.0.0.1) e confere tudo
            int test = Array.FindIndex(e.Args, a => a.Equals("--teste-chamada", StringComparison.OrdinalIgnoreCase));
            if (test >= 0 && test + 1 < e.Args.Length)
            {
                SelfTest.Run(this, e.Args[test + 1]);
                return;
            }
            // --teste-ligar <numero> <saida.txt>: liga de verdade com a conta salva e grava o SIP
            int dial = Array.FindIndex(e.Args, a => a.Equals("--teste-ligar", StringComparison.OrdinalIgnoreCase));
            if (dial >= 0 && dial + 2 < e.Args.Length)
            {
                SelfTest.RunDial(this, e.Args[dial + 1], e.Args[dial + 2]);
                return;
            }

            _mutex = new Mutex(true, MutexName, out _ownsMutex);
            if (!_ownsMutex)
            {
                // já está rodando: pede para a outra cópia abrir a janela e sai
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ShowEventName, out var ev)) { ev.Set(); ev.Dispose(); }
                }
                catch { /* ignore */ }
                Shutdown();
                return;
            }

            Settings = Settings.Load(out bool firstRun);
            History = CallHistory.Load();
            Phone = new Phone(Dispatcher);
            HookPhone();
            _tray = new TrayIcon(this);
            ListenForSecondInstance();

            if (firstRun)
            {
                // o interfone só toca com o app aberto: liga o "iniciar com o Windows" de cara
                AutoStart.Set(true);
                Settings.Save();
            }
            else if (AutoStart.IsEnabled()) AutoStart.Set(true); // regrava o caminho se o exe mudou de pasta

            Phone.Start(Settings);
            bool trayOnly = e.Args.Any(a => a.Equals("--bandeja", StringComparison.OrdinalIgnoreCase));

            // nunca atualiza no meio de uma chamada (fechar o app derrubaria a ligação): adia 10 min
            _updater = new Updater(() => Settings.AutoUpdate, Notify, Quit,
                inUse: () => Phone.Call != CallState.None,
                windowOpen: () => _main?.IsVisible == true);
            _updater.Start();
            // o MSI reabre o app sem argumentos: depois de uma atualização automática, só reabre a janela se ela estava aberta
            if (Updater.TakeUpdatedMarker(out bool windowWasOpen))
            {
                trayOnly = !windowWasOpen;
                Notify("IntercomWin atualizado", "Versão " + Updater.CurrentText + " instalada.");
            }

            if (!trayOnly) ShowMain();
            if (!Settings.IsConfigured) OpenSettings();
        }

        /// <summary>Liga os eventos do telefone à interface (também usado pelo --teste-chamada).</summary>
        internal void HookPhone()
        {
            Phone.LineChanged += () => _tray?.Refresh();
            Phone.CallChanged += OnCallChanged;
            Phone.CallFinished += r =>
            {
                History.Add(r);
                _tray?.Refresh();
                bool seen = _main?.IsVisible == true || _call?.IsVisible == true;
                if (r.IsMissed && !seen)
                    _tray?.Balloon(r.Kind == "recusada" ? "Chamada recusada (não perturbe)" : "Chamada perdida",
                        $"{r.Title} às {r.When:HH:mm}");
            };
        }

        void OnCallChanged()
        {
            var state = Phone.Call;
            if (state == CallState.Ringing)
            {
                if (Settings.Ring && !_ringer.IsRinging)
                    _ringer.Start(AudioDevices.SpeakerNumber(Settings.Speaker), Settings.RingVolume);
                ShowCallWindow();
            }
            else
            {
                _ringer.Stop();
                if (state == CallState.Calling || state == CallState.Active) ShowCallWindow();
                else if (_lastCall != CallState.None) _call?.ShowEnded(Phone.LastEndReason);
            }
            _lastCall = state;
            _tray?.Refresh();
        }

        void ShowCallWindow()
        {
            _call ??= new CallWindow(Phone);
            _call.ShowCall();
        }

        /// <summary>Para a campainha (a chamada continua tocando no porteiro).</summary>
        internal void SilenceRing() => _ringer.Stop();

        /// <summary>Clique na bandeja: com chamada, mostra o aviso; senão, a janela.</summary>
        internal void TrayClicked()
        {
            if (Phone.Call != CallState.None) ShowCallWindow();
            else ShowMain();
        }

        void ListenForSecondInstance()
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var thread = new Thread(() =>
            {
                try
                {
                    while (_showEvent.WaitOne())
                        Dispatcher.BeginInvoke(() => ShowMain());
                }
                catch { /* fechando */ }
            }) { IsBackground = true, Name = "IntercomWin.Abrir" };
            thread.Start();
        }

        /// <summary>Abre (ou traz para frente) a janela principal.</summary>
        internal void ShowMain()
        {
            _main ??= new MainWindow();
            _main.ShowAndActivate();
        }

        internal void OpenSettings()
        {
            if (_settings != null)
            {
                _settings.Activate();
                return;
            }
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
            _settings.Activate();
        }

        /// <summary>Grava, reinicia a linha (derruba a chamada em andamento) e avisa as janelas.</summary>
        internal void SaveSettings(Settings s)
        {
            bool lineChanged = LineKey(s) != LineKey(Settings);
            Settings = s;
            Settings.Save();
            if (lineChanged || Phone.Line == LineState.Off || Phone.Line == LineState.Error) Phone.Start(Settings);
            else Phone.UpdateOptions(Settings);
            SettingsChanged?.Invoke();
            _tray?.Refresh();
        }

        /// <summary>O que exige refazer o registro/porta (o resto vale na hora).</summary>
        static string LineKey(Settings s)
            => string.Join("|", s.Mode, s.Server, s.ServerPort, s.Extension, s.AuthUser, s.PasswordProtected.Length > 0 ? s.Password : "",
                s.DisplayName, s.LocalPort, s.RegisterExpiry);

        internal void ToggleDoNotDisturb()
        {
            var s = Settings.Clone();
            s.DoNotDisturb = !s.DoNotDisturb;
            SaveSettings(s);
        }

        /// <summary>Aviso do próprio app (balão da bandeja), usado pelo atualizador.</summary>
        internal void Notify(string title, string body) => _tray?.Balloon(title, body);

        internal void CheckForUpdates() => _ = _updater?.CheckAsync(manual: true);

        internal void ToggleAutoUpdate()
        {
            var s = Settings.Clone();
            s.AutoUpdate = !s.AutoUpdate;
            SaveSettings(s);
        }

        public void Quit()
        {
            IsQuitting = true;
            _ringer.Stop();
            Phone?.Stop();
            _tray?.Dispose();
            _tray = null;
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            IsQuitting = true;
            _tray?.Dispose();
            _showEvent?.Dispose();
            if (_ownsMutex)
            {
                try { _mutex?.ReleaseMutex(); } catch { /* ignore */ }
            }
            _mutex?.Dispose();
            base.OnExit(e);
        }
    }
}
