using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace IntercomWin
{
    /// <summary>Configurações: conta SIP (ramal ou IP direto), códigos da porta, vídeo do porteiro, som e geral.</summary>
    public partial class SettingsWindow : Window
    {
        readonly CameraPlayer _test;
        readonly Ringer _ringTest = new();
        readonly DispatcherTimer _ringStop;
        string _mic = "", _speaker = "";
        bool _testing;

        public SettingsWindow()
        {
            InitializeComponent();
            _test = new CameraPlayer(Dispatcher);
            _test.PropertyChanged += OnTestChanged;
            DataContext = _test;
            _ringStop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
            _ringStop.Tick += (_, _) => { _ringStop.Stop(); _ringTest.Stop(); };

            Scroller.MaxHeight = Math.Max(300, SystemParameters.WorkArea.Height - 230);
            LoadFrom(App.Settings);
            Closed += (_, _) =>
            {
                _test.PropertyChanged -= OnTestChanged;
                _test.Dispose();
                _ringTest.Dispose();
            };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        }

        void LoadFrom(Settings s)
        {
            Check(ModeGroup, s.Mode);
            ServerBox.Text = s.Server;
            ServerPortBox.Text = s.ServerPort.ToString();
            ExtensionBox.Text = s.Extension;
            PassBox.Password = s.Password;
            AuthUserBox.Text = s.AuthUser;
            DisplayNameBox.Text = s.DisplayName;
            LocalPortBox.Text = s.LocalPort.ToString();
            LoadShortcuts(s.Shortcuts);

            Door1CodeBox.Text = s.DoorCode1;
            Door1NameBox.Text = s.DoorName1;
            Door2CodeBox.Text = s.DoorCode2;
            Door2NameBox.Text = s.DoorName2;
            Check(DtmfGroup, s.DtmfMethod);
            HangupAfterOpenSwitch.IsChecked = s.HangupAfterOpen;

            Check(VideoGroup, s.VideoKind);
            VideoHostBox.Text = s.VideoHost;
            VideoPortBox.Text = s.VideoPort.ToString();
            VideoChannelBox.Text = s.VideoChannel.ToString();
            VideoUserBox.Text = s.VideoUser;
            VideoPassBox.Password = s.VideoPassword;
            VideoUrlBox.Text = s.VideoUrl;

            _mic = s.Microphone;
            _speaker = s.Speaker;
            MicText.Text = _mic.Length > 0 ? _mic : "Padrão do Windows";
            SpeakerText.Text = _speaker.Length > 0 ? _speaker : "Padrão do Windows";
            RingSwitch.IsChecked = s.Ring;
            RingVolumeSlider.Value = s.RingVolume;

            AutoStartSwitch.IsChecked = AutoStart.IsEnabled();
            DndSwitch.IsChecked = s.DoNotDisturb;
            AutoUpdateSwitch.IsChecked = s.AutoUpdate;
            VersionText.Text = "Ao abrir e a cada 6 horas, procura uma versão nova no GitHub e instala sozinho (nunca durante uma chamada). Versão atual: "
                + Updater.CurrentText + (Updater.IsInstalledCopy ? "." : " (cópia de desenvolvimento: não se atualiza).");
            ApplyMode();
            ApplyVideo();
        }

        /// <summary>Monta uma configuração nova a partir do formulário (campo esquecido aqui volta ao padrão).</summary>
        Settings Build(out string? error)
        {
            error = null;
            var s = new Settings
            {
                Mode = Selected(ModeGroup, "servidor"),
                Server = CleanServer(ServerBox.Text),
                ServerPort = ParsePort(ServerPortBox.Text, 5060),
                Extension = ExtensionBox.Text.Trim(),
                AuthUser = AuthUserBox.Text.Trim(),
                DisplayName = DisplayNameBox.Text.Trim(),
                LocalPort = ParsePort(LocalPortBox.Text, 5060),
                RegisterExpiry = App.Settings.RegisterExpiry,
                Shortcuts = ReadShortcuts(),
                DoorCode1 = Settings.CleanDtmf(Door1CodeBox.Text),
                DoorName1 = Door1NameBox.Text.Trim(),
                DoorCode2 = Settings.CleanDtmf(Door2CodeBox.Text),
                DoorName2 = Door2NameBox.Text.Trim(),
                DtmfMethod = Selected(DtmfGroup, "rfc2833"),
                HangupAfterOpen = HangupAfterOpenSwitch.IsChecked == true,
                VideoKind = Selected(VideoGroup, "nenhum"),
                VideoHost = DoorVideo.CleanHost(VideoHostBox.Text),
                VideoPort = ParsePort(VideoPortBox.Text, 554),
                VideoChannel = int.TryParse(VideoChannelBox.Text.Trim(), out int ch) && ch > 0 ? ch : 1,
                VideoUser = VideoUserBox.Text.Trim(),
                VideoUrl = VideoUrlBox.Text.Trim(),
                Microphone = _mic,
                Speaker = _speaker,
                Ring = RingSwitch.IsChecked == true,
                RingVolume = (int)Math.Round(RingVolumeSlider.Value),
                DoNotDisturb = DndSwitch.IsChecked == true,
                HistoryOpen = App.Settings.HistoryOpen, // não tem campo aqui: é o recolher da janela principal
                AutoUpdate = AutoUpdateSwitch.IsChecked == true,
            };
            s.Password = PassBox.Password;
            s.VideoPassword = VideoPassBox.Password;
            s.Normalize();

            if (s.Mode == "servidor" && (s.Server.Length == 0 || s.Extension.Length == 0))
                error = "Informe o servidor SIP e o ramal (ou escolha \"Sem servidor\").";
            else if (_shortcutRows.Exists(r => r.Number.Text.Trim().Length == 0 && (r.Name.Text.Trim().Length > 0 || r.Digits.Text.Trim().Length > 0)))
                error = "Informe o ramal de cada atalho (ou apague a linha).";
            else if (_shortcutRows.Exists(r => r.Digits.Text.Trim().Length > 0 && Settings.CleanDtmf(r.Digits.Text).Length == 0))
                error = "A tecla do atalho só pode ter números, * e #.";
            else if ((Door1CodeBox.Text.Trim().Length > 0 && s.DoorCode1.Length == 0) || (Door2CodeBox.Text.Trim().Length > 0 && s.DoorCode2.Length == 0))
                error = "O código da porta só pode ter números, * e #.";
            else if (s.VideoKind == "intelbras" && s.VideoHost.Length == 0)
                error = "Informe o IP do porteiro para o vídeo (ou escolha \"Sem vídeo\").";
            else if (s.VideoKind == "rtsp" && !s.VideoUrl.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase))
                error = "O endereço do vídeo deve começar com rtsp://";
            return s;
        }

        /// <summary>Aceita "sip:192.168.1.10:5060" ou "192.168.1.10:5060": o que vier depois do ":" vai para a porta.</summary>
        string CleanServer(string raw)
        {
            string h = (raw ?? "").Trim();
            if (h.StartsWith("sip:", StringComparison.OrdinalIgnoreCase)) h = h.Substring(4);
            int at = h.LastIndexOf('@');
            if (at >= 0) h = h.Substring(at + 1);
            int colon = h.IndexOf(':');
            if (colon > 0 && h.IndexOf(':', colon + 1) < 0)
            {
                if (int.TryParse(h.Substring(colon + 1), out int p) && p is > 0 and < 65536) ServerPortBox.Text = p.ToString();
                h = h.Substring(0, colon);
            }
            return h.Trim('/', ' ');
        }

        static int ParsePort(string text, int fallback)
            => int.TryParse((text ?? "").Trim(), out int p) && p is > 0 and < 65536 ? p : fallback;

        static void Check(Panel group, string value)
        {
            foreach (var rb in group.Children.OfType<RadioButton>()) rb.IsChecked = (string)rb.Tag == value;
        }

        static string Selected(Panel group, string fallback)
            => group.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? fallback;

        // ----- modo

        void Mode_Checked(object sender, RoutedEventArgs e) => ApplyMode();

        void ApplyMode()
        {
            if (ServerPanel == null) return; // ainda montando a janela
            bool direct = Selected(ModeGroup, "servidor") == "direto";
            ServerPanel.Visibility = direct ? Visibility.Collapsed : Visibility.Visible;
            DirectPanel.Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
            var ips = Phone.LocalAddresses();
            LocalIpText.Text = ips.Count == 0 ? "Sem rede" : string.Join("  ·  ", ips);
            ModeHelp.Text = direct
                ? "Como o TVIP sem servidor SIP: o porteiro liga direto para o IP deste computador, na porta SIP abaixo (5060). Funciona na mesma rede do porteiro."
                : "Este computador vira um ramal, como um TVIP 3000 registrado na central (servidor SIP do condomínio, CIP 850, Asterisk…). Peça ao instalador um ramal livre com senha e faça o porteiro chamar esse ramal.";
        }

        // ----- atalhos

        sealed class ShortcutRow
        {
            public Grid Root = null!;
            public TextBox Name = null!, Number = null!, Digits = null!;
            public Button IconBtn = null!;
            public string Icon = "ligar";
        }

        readonly System.Collections.Generic.List<ShortcutRow> _shortcutRows = new();

        void LoadShortcuts(System.Collections.Generic.List<Shortcut> list)
        {
            ShortcutRows.Children.Clear();
            _shortcutRows.Clear();
            foreach (var sc in list) AddShortcutRow(sc);
        }

        System.Collections.Generic.List<Shortcut> ReadShortcuts()
        {
            var list = new System.Collections.Generic.List<Shortcut>();
            foreach (var r in _shortcutRows)
            {
                if (r.Number.Text.Trim().Length == 0) continue;
                list.Add(new Shortcut { Name = r.Name.Text, Number = r.Number.Text, Digits = r.Digits.Text, Icon = r.Icon });
            }
            return list;
        }

        void AddShortcutRow(Shortcut sc)
        {
            var row = new ShortcutRow { Icon = sc.Icon };
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var w in new[] { 44.0, -1, 8, 84, 8, 84, 36 })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });

            row.IconBtn = new Button
            {
                Style = (Style)FindResource("IconBtn"),
                Width = 38, Height = 38,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Trocar o ícone"
            };
            row.IconBtn.Click += (_, _) =>
            {
                int i = Array.IndexOf(Shortcut.Icons, row.Icon);
                row.Icon = Shortcut.Icons[(i + 1) % Shortcut.Icons.Length];
                PaintIcon(row);
            };
            PaintIcon(row);

            TextBox Box(string text, string hint, int col)
            {
                var b = new TextBox { Style = (Style)FindResource("Input"), Text = text, Tag = hint };
                Grid.SetColumn(b, col);
                g.Children.Add(b);
                return b;
            }
            g.Children.Add(row.IconBtn);
            row.Name = Box(sc.Name, "Ex.: Portaria", 1);
            row.Number = Box(sc.Number, "Ex.: 00", 3);
            row.Digits = Box(sc.Digits, "Nenhuma", 5);

            var del = new Button { Style = (Style)FindResource("MiniIconBtn"), Content = "", FontSize = 13, Width = 30, Height = 30, ToolTip = "Remover este atalho", HorizontalAlignment = HorizontalAlignment.Right };
            del.Click += (_, _) => { ShortcutRows.Children.Remove(g); _shortcutRows.Remove(row); };
            Grid.SetColumn(del, 6);
            g.Children.Add(del);

            row.Root = g;
            _shortcutRows.Add(row);
            ShortcutRows.Children.Add(g);
        }

        static void PaintIcon(ShortcutRow row)
        {
            var sc = new Shortcut { Icon = row.Icon };
            row.IconBtn.Content = sc.GlyphText;
            row.IconBtn.Foreground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(sc.GlyphColor)!;
        }

        void AddShortcut_Click(object sender, RoutedEventArgs e)
        {
            AddShortcutRow(new Shortcut());
            _shortcutRows[^1].Name.Focus();
        }

        void ResetShortcuts_Click(object sender, RoutedEventArgs e) => LoadShortcuts(Shortcut.Defaults());

        // ----- vídeo

        void Video_Checked(object sender, RoutedEventArgs e) => ApplyVideo();

        void ApplyVideo()
        {
            if (VideoPanel == null) return;
            string kind = Selected(VideoGroup, "nenhum");
            VideoPanel.Visibility = kind == "nenhum" ? Visibility.Collapsed : Visibility.Visible;
            VideoHostRow.Visibility = kind == "intelbras" ? Visibility.Visible : Visibility.Collapsed;
            VideoUrlRow.Visibility = kind == "rtsp" ? Visibility.Visible : Visibility.Collapsed;
            if (kind == "nenhum" && _testing) StopTest();
        }

        void VideoTest_Click(object sender, RoutedEventArgs e)
        {
            if (_testing) { StopTest(); return; }
            var s = Build(out _);
            if (!DoorVideo.IsEnabled(s))
            {
                VideoTestText.Text = "Preencha o endereço do vídeo primeiro.";
                return;
            }
            _testing = true;
            VideoTestGlyph.Text = "";
            VideoTestLabel.Text = "Parar";
            _test.Start(DoorVideo.Get(s, high: false), audio: false, maxWidth: 640);
        }

        void StopTest()
        {
            _testing = false;
            _test.Stop();
            VideoTestGlyph.Text = "";
            VideoTestLabel.Text = "Testar";
            VideoTestText.Text = "Confira se a imagem da rua aparece.";
            PreviewGlyph.Visibility = Visibility.Visible;
        }

        void OnTestChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_testing) return;
            PreviewGlyph.Visibility = _test.HasFrame ? Visibility.Collapsed : Visibility.Visible;
            VideoTestText.Text = _test.State switch
            {
                CameraState.Live => "Funcionou! " + _test.Resolution,
                CameraState.AuthFailed => "Usuário ou senha do porteiro recusados.",
                _ => _test.StatusText
            };
        }

        // ----- som

        void MicBtn_Click(object sender, RoutedEventArgs e)
            => ShowDevicePicker(MicBtn, AudioDevices.Microphones(), _mic, name => { _mic = name; MicText.Text = name.Length > 0 ? name : "Padrão do Windows"; });

        void SpeakerBtn_Click(object sender, RoutedEventArgs e)
            => ShowDevicePicker(SpeakerBtn, AudioDevices.Speakers(), _speaker, name => { _speaker = name; SpeakerText.Text = name.Length > 0 ? name : "Padrão do Windows"; });

        static void ShowDevicePicker(Button anchor, System.Collections.Generic.List<string> devices, string current, Action<string> pick)
        {
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            void Add(string label, string value)
            {
                var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = value == current };
                item.Click += (_, _) => pick(value);
                menu.Items.Add(item);
            }
            Add("Padrão do Windows", "");
            foreach (var d in devices) Add(d, d);
            menu.IsOpen = true;
        }

        void RingTest_Click(object sender, RoutedEventArgs e)
        {
            _ringStop.Stop();
            _ringTest.Start(AudioDevices.SpeakerNumber(_speaker), (int)Math.Round(RingVolumeSlider.Value));
            _ringStop.Start();
        }

        // ----- rodapé

        void Save_Click(object sender, RoutedEventArgs e)
        {
            var s = Build(out string? error);
            if (error != null)
            {
                ErrorText.Text = error;
                return;
            }
            AutoStart.Set(AutoStartSwitch.IsChecked == true);
            App.Current.SaveSettings(s);
            Close();
        }

        void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try { DragMove(); } catch { /* ignore */ }
        }
    }
}
