using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace IntercomWin
{
    /// <summary>
    /// Aviso de chamada no canto da tela (acima da barra de tarefas): vídeo do porteiro, quem é, e os botões
    /// Atender / Recusar e, na chamada, Mudo / Abrir porta / Desligar. Não rouba o foco de quem está digitando.
    /// </summary>
    public partial class CallWindow : Window
    {
        readonly Phone _phone;
        readonly CameraPlayer _video;
        readonly DispatcherTimer _clock;
        readonly DispatcherTimer _hideLater;
        Storyboard? _pulse;
        bool _videoStarted;

        /// <summary>Modo --captura: não liga vídeo nem relógio.</summary>
        internal bool Demo { get; set; }

        internal CallWindow(Phone phone)
        {
            _phone = phone;
            InitializeComponent();
            _video = new CameraPlayer(Dispatcher);
            _video.PropertyChanged += OnVideoChanged;
            DataContext = _video;

            _clock = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            _clock.Tick += (_, _) => UpdateSubtitle();
            _hideLater = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(1.8) };
            _hideLater.Tick += (_, _) => { _hideLater.Stop(); if (_phone.Call == CallState.None) HideCall(); };

            BuildKeypad();
            _phone.CallChanged += Refresh;
            SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeNoActivateToolWindow(hwnd);
            };
            SizeChanged += (_, _) => PlaceBottomRight();
            Closed += (_, _) =>
            {
                _phone.CallChanged -= Refresh;
                _video.PropertyChanged -= OnVideoChanged;
                _video.Dispose();
                _clock.Stop();
            };
        }

        /// <summary>Mostra (ou atualiza) o aviso para a chamada atual.</summary>
        internal void ShowCall()
        {
            _hideLater.Stop();
            Refresh();
            if (!IsVisible) Show();
            PlaceBottomRight();
            StartVideo();
        }

        /// <summary>A chamada terminou: mostra o motivo por um instante e some.</summary>
        internal void ShowEnded(string reason)
        {
            Refresh();
            SubtitleText.Text = reason.Length > 0 ? reason : "Chamada encerrada";
            if (IsVisible) _hideLater.Start();
            else HideCall();
        }

        void HideCall()
        {
            Hide();
            StopVideo();
            _pulse?.Stop(this);
        }

        void PlaceBottomRight()
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth;
            Top = wa.Bottom - ActualHeight;
        }

        // ----- vídeo

        void StartVideo()
        {
            if (Demo || _videoStarted) return;
            var s = App.Settings;
            bool on = DoorVideo.IsEnabled(s);
            if (!on) { ShowPlaceholder(true); return; }
            _videoStarted = true;
            _video.Muted = true; // o som vem pela chamada SIP
            _video.Start(DoorVideo.Get(s, high: false), audio: false, maxWidth: 800);
        }

        void StopVideo()
        {
            if (!_videoStarted) return;
            _videoStarted = false;
            _video.Stop();
        }

        void OnVideoChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(CameraPlayer.HasFrame) or nameof(CameraPlayer.StatusText) or nameof(CameraPlayer.State) or null)
            {
                bool frame = _video.HasFrame;
                ShowPlaceholder(!frame);
                bool status = _videoStarted && !_video.IsLive;
                VideoStatusBox.Visibility = status ? Visibility.Visible : Visibility.Collapsed;
                VideoStatus.Text = "Vídeo: " + _video.StatusText;
            }
        }

        void ShowPlaceholder(bool show) => Placeholder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        // ----- estado

        void Refresh()
        {
            var call = _phone.Call;
            var info = _phone.Current;
            var s = App.Settings;
            if (info != null) TitleText.Text = info.Title;

            bool ringing = call == CallState.Ringing;
            bool calling = call == CallState.Calling;
            bool active = call == CallState.Active;
            AnswerBtn.Visibility = ringing ? Visibility.Visible : Visibility.Collapsed;
            RejectBtn.Visibility = ringing ? Visibility.Visible : Visibility.Collapsed;
            MuteBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            HangupBtn.Visibility = active || calling ? Visibility.Visible : Visibility.Collapsed;
            HangupBtn.Tag = calling ? "Cancelar" : "Desligar";
            // as portas aparecem já tocando (atender + abrir é o caso comum), mas só funcionam atendido
            Door1Btn.Visibility = (ringing || active) && s.DoorCode1.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Door2Btn.Visibility = (ringing || active) && s.DoorCode2.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Door1Btn.Tag = s.DoorName1;
            Door2Btn.Tag = s.DoorName2;
            MuteBtn.Content = _phone.Muted ? "" : "";
            MuteBtn.Background = _phone.Muted ? System.Windows.Media.Brushes.White : (System.Windows.Media.Brush)FindResource("CardBg");
            MuteBtn.Foreground = _phone.Muted ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
            MuteBtn.Tag = _phone.Muted ? "Mudo (ligado)" : "Mudo";
            if (info?.DoorOpened == true) Door1Btn.Tag = "Porta aberta ✓";
            KeypadBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (!active) ShowKeypad(false);

            if (ringing) StartPulse(); else _pulse?.Stop(this);
            if (active || calling) _clock.Start(); else _clock.Stop();
            UpdateSubtitle();
        }

        void UpdateSubtitle()
        {
            var info = _phone.Current;
            switch (_phone.Call)
            {
                case CallState.Ringing:
                    SubtitleText.Text = info != null && info.Name.Length > 0 && info.Number.Length > 0
                        ? $"Tocando… · {info.Number}" : "Tocando…";
                    break;
                case CallState.Calling:
                    SubtitleText.Text = info != null && info.AutoDigits.Length > 0
                        ? $"Chamando {info.Number}… · ao atender, digita {info.AutoDigits}"
                        : "Chamando…";
                    break;
                case CallState.Active:
                    var since = info?.AnsweredAt ?? DateTime.Now;
                    SubtitleText.Text = "Em chamada · " + CallRecord.FormatDuration((int)(DateTime.Now - since).TotalSeconds);
                    break;
            }
        }

        void StartPulse()
        {
            if (Demo) return;
            if (_pulse == null)
            {
                _pulse = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                foreach (string prop in new[] { "ScaleX", "ScaleY" })
                {
                    var a = new DoubleAnimation(0.7, 1.45, TimeSpan.FromSeconds(1.3)) { EasingFunction = ease };
                    Storyboard.SetTargetName(a, "PulseScale");
                    Storyboard.SetTargetProperty(a, new PropertyPath("Scale" + prop.Substring(5)));
                    _pulse.Children.Add(a);
                }
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(1.3));
                Storyboard.SetTargetName(fade, "Pulse");
                Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
                _pulse.Children.Add(fade);
            }
            _pulse.Begin(this, true);
        }

        // ----- botões

        void Answer_Click(object sender, RoutedEventArgs e) => _phone.Answer();
        void Reject_Click(object sender, RoutedEventArgs e) => _phone.Reject();
        void Hangup_Click(object sender, RoutedEventArgs e) => _phone.Hangup();
        void Mute_Click(object sender, RoutedEventArgs e) => _phone.Muted = !_phone.Muted;
        void Door1_Click(object sender, RoutedEventArgs e) => OpenDoor(1);
        void Door2_Click(object sender, RoutedEventArgs e) => OpenDoor(2);

        async void OpenDoor(int which)
        {
            // tocando: atende primeiro (o porteiro só aceita o código dentro da chamada)
            if (_phone.Call == CallState.Ringing)
            {
                _phone.Answer();
                for (int i = 0; i < 40 && _phone.Call == CallState.Ringing; i++) await System.Threading.Tasks.Task.Delay(100);
                await System.Threading.Tasks.Task.Delay(400); // o áudio (e o canal do DTMF) acabou de abrir
            }
            if (_phone.Call != CallState.Active) return;
            bool ok = await _phone.OpenDoor(which);
            if (!ok) SubtitleText.Text = "Não foi possível mandar o código da porta";
        }

        // ----- teclado

        void BuildKeypad()
        {
            foreach (char k in "123456789*0#")
            {
                var b = new System.Windows.Controls.Button
                {
                    Content = k.ToString(),
                    Style = (Style)FindResource("Btn"),
                    Background = (System.Windows.Media.Brush)FindResource("CardBg"),
                    FontSize = 18,
                    Height = 42,
                    Margin = new Thickness(4),
                    Padding = new Thickness(0)
                };
                char key = k;
                b.Click += (_, _) => PressKey(key);
                KeypadGrid.Children.Add(b);
            }
        }

        void PressKey(char key)
        {
            if (_phone.Call != CallState.Active) return;
            _phone.SendKey(key);
            string typed = KeypadTyped.Text.Trim() + key;
            KeypadTyped.Text = typed.Length > 16 ? typed.Substring(typed.Length - 16) : typed;
        }

        /// <summary>Modo --captura: mostra o teclado aberto com algo já digitado.</summary>
        internal void ShowKeypadDemo(string typed)
        {
            ShowKeypad(true);
            KeypadTyped.Text = typed;
        }

        void Keypad_Click(object sender, RoutedEventArgs e) => ShowKeypad(KeypadArea.Visibility != Visibility.Visible);

        void ShowKeypad(bool show)
        {
            KeypadArea.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            KeypadBtn.Background = show ? System.Windows.Media.Brushes.White : (System.Windows.Media.Brush)FindResource("CardBg");
            KeypadBtn.Foreground = show ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
            if (!show) KeypadTyped.Text = " ";
        }

        void Hide_Click(object sender, RoutedEventArgs e)
        {
            App.Current.SilenceRing();
            HideCall();
        }

        void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try { DragMove(); } catch { /* ignore */ }
        }
    }
}
