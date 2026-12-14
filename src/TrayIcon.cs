using System;
using System.Collections.Generic;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace IntercomWin
{
    /// <summary>
    /// Ícone da bandeja com uma bolinha de estado (verde = pronto, amarelo = conectando, vermelho = erro,
    /// azul = tocando). Clique abre a janela (ou o aviso, se estiver tocando); botão direito mostra o menu.
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        readonly App _app;
        readonly WinForms.NotifyIcon _icon;
        readonly Drawing.Icon _baseIcon;
        readonly Dictionary<string, Drawing.Icon> _icons = new();
        readonly WinForms.ToolStripMenuItem _status, _dnd, _startup;
        readonly System.Collections.Generic.List<WinForms.ToolStripItem> _shortcutItems = new();
        bool _disposed;

        public TrayIcon(App app)
        {
            _app = app;
            _baseIcon = LoadIcon();

            var menu = new WinForms.ContextMenuStrip
            {
                Renderer = new DarkRenderer(),
                ShowImageMargin = true,
                Font = new Drawing.Font("Segoe UI", 9.5f)
            };

            _status = new WinForms.ToolStripMenuItem("Desligado") { Enabled = false };
            var open = new WinForms.ToolStripMenuItem("Abrir", null, (_, _) => _app.ShowMain());
            open.Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold);
            _dnd = new WinForms.ToolStripMenuItem("Não perturbe", null, (_, _) => _app.ToggleDoNotDisturb());
            _startup = new WinForms.ToolStripMenuItem("Iniciar com o Windows", null, (_, _) => AutoStart.Set(!AutoStart.IsEnabled()));

            var autoUpdate = new WinForms.ToolStripMenuItem("Atualizar automaticamente", null, (_, _) => _app.ToggleAutoUpdate());

            menu.Items.AddRange(new WinForms.ToolStripItem[]
            {
                new WinForms.ToolStripMenuItem("IntercomWin  v" + Updater.CurrentText) { Enabled = false },
                _status,
                new WinForms.ToolStripSeparator(),
                open,
                new WinForms.ToolStripMenuItem("Configurações…", null, (_, _) => _app.OpenSettings()),
                new WinForms.ToolStripSeparator(),
                _dnd,
                _startup,
                autoUpdate,
                new WinForms.ToolStripMenuItem("Procurar atualizações", null, (_, _) => _app.CheckForUpdates()),
                new WinForms.ToolStripMenuItem("Abrir pasta de dados (log)", null, (_, _) => Native.OpenUri(Settings.Folder)),
                new WinForms.ToolStripSeparator(),
                new WinForms.ToolStripMenuItem("Sair", null, (_, _) => _app.Quit())
            });
            menu.Opening += (_, _) =>
            {
                _status.Text = Shorten(App.Phone.LineText, 60);
                RebuildShortcuts(menu, open);
                _dnd.Checked = App.Settings.DoNotDisturb;
                _startup.Checked = AutoStart.IsEnabled();
                autoUpdate.Checked = App.Settings.AutoUpdate;
            };

            _icon = new WinForms.NotifyIcon
            {
                Icon = _baseIcon,
                Text = "IntercomWin",
                ContextMenuStrip = menu,
                Visible = true
            };
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left) _app.TrayClicked();
            };
            Refresh();
        }

        /// <summary>Recoloca os atalhos (Portaria, Guarita, Abrir porta...) logo abaixo de "Abrir".</summary>
        void RebuildShortcuts(WinForms.ContextMenuStrip menu, WinForms.ToolStripItem after)
        {
            foreach (var it in _shortcutItems) { menu.Items.Remove(it); it.Dispose(); }
            _shortcutItems.Clear();
            bool canDial = App.Phone.Call == CallState.None && App.Phone.Line != LineState.Off;
            int at = menu.Items.IndexOf(after) + 1;
            foreach (var sc in App.Settings.Shortcuts)
            {
                var s = sc;
                var item = new WinForms.ToolStripMenuItem(s.Name, null, (_, _) => App.Phone.Dial(s.Number, s.Name, s.Digits))
                {
                    Enabled = canDial,
                    ShortcutKeyDisplayString = s.Digits.Length > 0 ? $"{s.Number} + {s.Digits}" : s.Number,
                    ShowShortcutKeys = true
                };
                menu.Items.Insert(at++, item);
                _shortcutItems.Add(item);
            }
        }

        /// <summary>Atualiza bolinha e dica conforme a linha/chamada.</summary>
        public void Refresh()
        {
            if (_disposed) return;
            var p = App.Phone;
            string key;
            string tip;
            if (p.Call == CallState.Ringing) { key = "ring"; tip = "Interfone tocando!"; }
            else if (p.Call != CallState.None) { key = "call"; tip = "Em chamada"; }
            else if (App.Settings.DoNotDisturb && p.Line == LineState.Online) { key = "dnd"; tip = "Não perturbe"; }
            else
            {
                key = p.Line switch { LineState.Online => "on", LineState.Connecting => "wait", LineState.Error => "err", _ => "off" };
                tip = p.LineText;
            }
            int missed = App.History.UnseenMissed;
            if (missed > 0) tip = (missed == 1 ? "1 chamada perdida · " : $"{missed} chamadas perdidas · ") + tip;
            _icon.Icon = IconFor(missed > 0 && key == "on" ? "missed" : key);
            _icon.Text = Shorten("IntercomWin · " + tip, 63);
        }

        Drawing.Icon IconFor(string key)
        {
            if (_icons.TryGetValue(key, out var cached)) return cached;
            Drawing.Color? dot = key switch
            {
                "on" => null,
                "wait" => Drawing.Color.FromArgb(255, 214, 10),
                "err" => Drawing.Color.FromArgb(255, 69, 58),
                "missed" => Drawing.Color.FromArgb(255, 69, 58),
                "ring" or "call" => Drawing.Color.FromArgb(48, 209, 88),
                "dnd" => Drawing.Color.FromArgb(142, 142, 147),
                _ => Drawing.Color.FromArgb(142, 142, 147)
            };
            var size = WinForms.SystemInformation.SmallIconSize;
            using var bmp = new Drawing.Bitmap(size.Width, size.Height);
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.DrawIcon(_baseIcon, new Drawing.Rectangle(0, 0, size.Width, size.Height));
                if (key == "off")
                {
                    // desligado: ícone apagado
                    using var veil = new Drawing.SolidBrush(Drawing.Color.FromArgb(150, 30, 30, 32));
                    g.FillRectangle(veil, 0, 0, size.Width, size.Height);
                }
                if (dot is Drawing.Color c)
                {
                    float d = size.Width * 0.5f;
                    var r = new Drawing.RectangleF(size.Width - d - 0.5f, size.Height - d - 0.5f, d, d);
                    using var ring = new Drawing.SolidBrush(Drawing.Color.FromArgb(30, 30, 32));
                    g.FillEllipse(ring, Drawing.RectangleF.Inflate(r, 1.2f, 1.2f));
                    using var fill = new Drawing.SolidBrush(c);
                    g.FillEllipse(fill, r);
                }
            }
            var icon = Drawing.Icon.FromHandle(bmp.GetHicon());
            _icons[key] = icon;
            return icon;
        }

        static string Shorten(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        /// <summary>Balão do Windows (ex.: chamada perdida com o app escondido).</summary>
        public void Balloon(string title, string text)
        {
            if (_disposed) return;
            try { _icon.ShowBalloonTip(5000, title, text, WinForms.ToolTipIcon.None); }
            catch (Exception ex) { Log.Error(ex); }
        }

        static Drawing.Icon LoadIcon()
        {
            try
            {
                var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
                if (res != null)
                {
                    using var s = res.Stream;
                    return new Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize);
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            return Drawing.SystemIcons.Application;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _icon.Visible = false;
            _icon.Dispose();
        }

        // ----- menu escuro (igual ao do NotchyWin, AudioWin e SecurityWin)

        sealed class DarkColors : WinForms.ProfessionalColorTable
        {
            static readonly Drawing.Color Bg = Drawing.Color.FromArgb(30, 30, 32);
            static readonly Drawing.Color Hover = Drawing.Color.FromArgb(52, 52, 57);
            static readonly Drawing.Color Line = Drawing.Color.FromArgb(58, 58, 62);

            public override Drawing.Color ToolStripDropDownBackground => Bg;
            public override Drawing.Color ImageMarginGradientBegin => Bg;
            public override Drawing.Color ImageMarginGradientMiddle => Bg;
            public override Drawing.Color ImageMarginGradientEnd => Bg;
            public override Drawing.Color MenuBorder => Line;
            public override Drawing.Color MenuItemBorder => Hover;
            public override Drawing.Color MenuItemSelected => Hover;
            public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
            public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
            public override Drawing.Color SeparatorDark => Line;
            public override Drawing.Color SeparatorLight => Bg;
            public override Drawing.Color CheckBackground => Bg;
            public override Drawing.Color CheckSelectedBackground => Hover;
            public override Drawing.Color CheckPressedBackground => Hover;
        }

        sealed class DarkRenderer : WinForms.ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

            protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Drawing.Color.FromArgb(240, 240, 244) : Drawing.Color.FromArgb(140, 140, 146);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                var g = e.Graphics;
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var pen = new Drawing.Pen(Drawing.Color.FromArgb(10, 132, 255), 2f);
                g.DrawLines(pen, new[]
                {
                    new Drawing.PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f),
                    new Drawing.PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
                    new Drawing.PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.30f)
                });
            }
        }
    }
}
