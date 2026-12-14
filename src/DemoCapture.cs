using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IntercomWin
{
    /// <summary>
    /// Modo escondido <c>IntercomWin.exe --captura &lt;pasta&gt;</c>: abre as janelas com dados de exemplo
    /// (pasta de dados temporária, sem rede) e salva <c>principal.png</c>, <c>chamada-tocando.png</c>,
    /// <c>chamada-atendida.png</c>, <c>chamada-teclado.png</c> e <c>configuracoes.png</c>. Use para regerar os prints de <c>docs/</c>.
    /// </summary>
    internal static class DemoCapture
    {
        public static void Run(App app, string folder)
        {
            Directory.CreateDirectory(folder);
            Settings.FolderOverride = Path.Combine(Path.GetTempPath(), "IntercomWin-captura-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            App.Settings = new Settings
            {
                Mode = "servidor",
                Server = "192.168.1.10",
                Extension = "1001",
                DisplayName = "Escritório",
                DoorCode1 = "1",
                DoorName1 = "Abrir porta",
                DoorCode2 = "2",
                DoorName2 = "Abrir portão",
                VideoKind = "intelbras",
                VideoHost = "192.168.1.50",
            };
            App.InitForTest(new Phone(app.Dispatcher));
            var now = DateTime.Now;
            App.History.Add(new CallRecord { When = now.AddMinutes(-12), Kind = "recebida", Name = "Portaria", Number = "100", Seconds = 38, DoorOpened = true });
            App.History.Add(new CallRecord { When = now.AddHours(-3), Kind = "perdida", Name = "Portaria", Number = "100" });
            App.History.Add(new CallRecord { When = now.AddDays(-1).AddHours(-2), Kind = "feita", Name = "Abrir portão", Number = "00", Seconds = 6, DoorOpened = true });
            App.History.Add(new CallRecord { When = now.AddDays(-2), Kind = "recebida", Name = "Portão garagem", Number = "101", Seconds = 22, DoorOpened = true });
            // o histórico mostra o mais novo primeiro: reinsere na ordem certa
            var items = new System.Collections.Generic.List<CallRecord>(App.History.Items);
            items.Sort((a, b) => b.When.CompareTo(a.When));
            App.History.Items.Clear();
            foreach (var r in items) App.History.Items.Add(r);

            app.Dispatcher.BeginInvoke(async () =>
            {
                try { await Capture(app, folder); }
                catch (Exception ex) { Log.Error(ex); }
                app.Shutdown();
            });
        }

        static async Task Capture(App app, string folder)
        {
            var phone = App.Phone;
            phone.SetDemo(LineState.Online, "Ramal 1001 registrado em 192.168.1.10", CallState.None, null);

            var main = new MainWindow { Demo = true, Left = -4000, Top = 0, ShowActivated = false };
            main.Show();
            await Settle();
            Save(main, Path.Combine(folder, "principal.png"));
            main.Close();

            var info = new CallInfo { Incoming = true, Name = "Portaria", Number = "100" };
            var call = new CallWindow(phone) { Demo = true };
            phone.SetDemo(LineState.Online, "Ramal 1001 registrado em 192.168.1.10", CallState.Ringing, info);
            call.ShowCall();
            call.Left = -4000;
            await Settle();
            Save(call, Path.Combine(folder, "chamada-tocando.png"));

            info.AnsweredAt = DateTime.Now.AddSeconds(-14);
            phone.SetDemo(LineState.Online, "Ramal 1001 registrado em 192.168.1.10", CallState.Active, info);
            await Settle();
            Save(call, Path.Combine(folder, "chamada-atendida.png"));

            call.ShowKeypadDemo("1");
            await Settle();
            Save(call, Path.Combine(folder, "chamada-teclado.png"));
            call.Close();

            var settings = new SettingsWindow { Left = -4000, Top = 0, ShowActivated = false };
            settings.Show();
            await Settle();
            Save(settings, Path.Combine(folder, "configuracoes.png"));
            settings.Close();
        }

        static async Task Settle()
        {
            await Task.Delay(400);
            await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        /// <summary>Salva o conteúdo da janela (com a sombra e a transparência) em PNG, 2× para ficar nítido.</summary>
        static void Save(Window w, string file)
        {
            if (w.Content is not FrameworkElement root) return;
            root.UpdateLayout();
            const double scale = 2;
            // o Render desenha o cartão deslocado pela margem (onde fica a sombra): a imagem precisa caber tudo
            var m = root.Margin;
            int width = (int)Math.Ceiling((root.ActualWidth + m.Left + m.Right) * scale);
            int height = (int)Math.Ceiling((root.ActualHeight + m.Top + m.Bottom) * scale);
            var rtb = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(file);
            enc.Save(fs);
        }
    }
}
