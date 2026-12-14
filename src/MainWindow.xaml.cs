using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace IntercomWin
{
    /// <summary>Janela principal: estado da linha, câmera do porteiro ao vivo, ligar para o porteiro e histórico.</summary>
    public partial class MainWindow : Window
    {
        readonly CameraPlayer _video;
        bool _videoOn;

        /// <summary>Modo --captura: não liga vídeo.</summary>
        internal bool Demo { get; set; }

        public MainWindow()
        {
            InitializeComponent();
            _video = new CameraPlayer(Dispatcher);
            _video.PropertyChanged += OnVideoChanged;
            DataContext = _video;
            HistoryList.ItemsSource = App.History.Items;

            SourceInitialized += (_, _) => Native.StyleWindow(new WindowInteropHelper(this).Handle);
            App.Phone.LineChanged += RefreshLine;
            App.Phone.CallChanged += RefreshLine;
            App.History.Changed += RefreshHistory;
            App.Current.SettingsChanged += OnSettingsChanged;
            Closing += (_, e) =>
            {
                // fechar = esconder (o app continua na bandeja para atender)
                if (App.Current.IsQuitting) return;
                e.Cancel = true;
                HideToTray();
            };
            Closed += (_, _) =>
            {
                App.Phone.LineChanged -= RefreshLine;
                App.Phone.CallChanged -= RefreshLine;
                App.History.Changed -= RefreshHistory;
                App.Current.SettingsChanged -= OnSettingsChanged;
                _video.Dispose();
            };
            IsVisibleChanged += (_, _) => { if (IsVisible && App.Settings.HistoryOpen) App.History.MarkSeen(); };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) HideToTray(); };

            OnSettingsChanged();
            RefreshLine();
            RefreshHistory();
        }

        internal void ShowAndActivate()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        void HideToTray()
        {
            StopVideo();
            Hide();
        }

        void OnSettingsChanged()
        {
            var s = App.Settings;
            ShortcutList.ItemsSource = s.Shortcuts;
            ShortcutList.Visibility = s.Shortcuts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool video = DoorVideo.IsEnabled(s);
            VideoBtn.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            VideoIdleText.Text = video
                ? "Câmera do porteiro"
                : "Para ver a rua, informe o vídeo do porteiro nas Configurações.";
            if (_videoOn) { StopVideo(); if (video) StartVideo(); }
        }

        void RefreshLine()
        {
            var p = App.Phone;
            StatusText.Text = p.LineText;
            StatusDot.Fill = p.Line switch
            {
                LineState.Online => new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58)),
                LineState.Connecting => new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A)),
                LineState.Error => new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)),
                _ => new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93))
            };
            bool canDial = p.Call == CallState.None && p.Line != LineState.Off;
            DialBtn.IsEnabled = canDial;
            ShortcutList.IsEnabled = canDial;
        }

        internal void RefreshHistory()
        {
            bool empty = App.History.Items.Count == 0;
            bool open = App.Settings.HistoryOpen;
            EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ClearBtn.Visibility = empty || !open ? Visibility.Collapsed : Visibility.Visible;
            HistoryCard.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            HistoryChevronRotate.Angle = open ? 0 : -90;
            // recolhido, as perdidas ainda não vistas aparecem num selo ao lado do título
            int missed = App.History.UnseenMissed;
            MissedBadge.Visibility = !open && missed > 0 ? Visibility.Visible : Visibility.Collapsed;
            MissedBadgeText.Text = missed == 1 ? "1 perdida" : $"{missed} perdidas";
            if (IsVisible && open) App.History.MarkSeen();
        }

        void HistoryHeader_Click(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, ClearBtn)) return; // clique no "Limpar"
            var s = App.Settings.Clone();
            s.HistoryOpen = !s.HistoryOpen;
            App.Current.SaveSettings(s); // não mexe na linha (não muda nada do registro)
            RefreshHistory();
        }

        static bool IsInside(DependencyObject d, DependencyObject parent)
        {
            for (var x = d; x != null; x = VisualTreeHelper.GetParent(x))
                if (x == parent) return true;
            return false;
        }

        // ----- vídeo

        void Video_Click(object sender, RoutedEventArgs e)
        {
            if (_videoOn) StopVideo(); else StartVideo();
        }

        void VideoStop_Click(object sender, RoutedEventArgs e) => StopVideo();

        void StartVideo()
        {
            if (Demo || !DoorVideo.IsEnabled(App.Settings)) return;
            _videoOn = true;
            _video.Muted = true;
            _video.Start(DoorVideo.Get(App.Settings, high: true), audio: false, maxWidth: 1280);
            UpdateVideoUi();
        }

        void StopVideo()
        {
            if (!_videoOn) return;
            _videoOn = false;
            _video.Stop();
            UpdateVideoUi();
        }

        void OnVideoChanged(object? sender, PropertyChangedEventArgs e) => UpdateVideoUi();

        void UpdateVideoUi()
        {
            bool frame = _video.HasFrame;
            VideoIdle.Visibility = frame ? Visibility.Collapsed : Visibility.Visible;
            VideoStopBtn.Visibility = _videoOn ? Visibility.Visible : Visibility.Collapsed;
            VideoBtn.Visibility = _videoOn || !DoorVideo.IsEnabled(App.Settings) ? Visibility.Collapsed : Visibility.Visible;
            bool status = _videoOn && !_video.IsLive;
            VideoStatusBox.Visibility = status ? Visibility.Visible : Visibility.Collapsed;
            VideoStatus.Text = _video.StatusText;
            if (_videoOn && !frame) VideoIdleText.Text = _video.StatusText;
            else if (!_videoOn) VideoIdleText.Text = DoorVideo.IsEnabled(App.Settings)
                ? "Câmera do porteiro"
                : "Para ver a rua, informe o vídeo do porteiro nas Configurações.";
        }

        // ----- ações

        void Shortcut_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is Shortcut sc) App.Phone.Dial(sc.Number, sc.Name, sc.Digits);
        }

        void Dial_Click(object sender, RoutedEventArgs e) => Dial();

        void DialBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Dial();
        }

        void Dial()
        {
            string target = DialBox.Text.Trim();
            if (target.Length == 0) { DialBox.Focus(); return; }
            App.Phone.Dial(target);
        }

        void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (ClearBtn.Content as string == "Limpar")
            {
                ClearBtn.Content = "Clique de novo para apagar";
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                t.Tick += (_, _) => { t.Stop(); ClearBtn.Content = "Limpar"; };
                t.Start();
                return;
            }
            ClearBtn.Content = "Limpar";
            App.History.Clear();
        }

        void Settings_Click(object sender, RoutedEventArgs e) => App.Current.OpenSettings();
        void Close_Click(object sender, RoutedEventArgs e) => HideToTray();

        void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try { DragMove(); } catch { /* ignore */ }
        }
    }
}
