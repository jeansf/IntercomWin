using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace IntercomWin
{
    /// <summary>Uma chamada do histórico. <see cref="Kind"/> = "recebida" | "perdida" | "feita" | "recusada".</summary>
    internal sealed class CallRecord
    {
        [JsonPropertyName("quando")] public DateTime When { get; set; } = DateTime.Now;
        [JsonPropertyName("tipo")] public string Kind { get; set; } = "recebida";
        [JsonPropertyName("de")] public string Name { get; set; } = "";
        [JsonPropertyName("numero")] public string Number { get; set; } = "";
        [JsonPropertyName("duracaoSegundos")] public int Seconds { get; set; }
        [JsonPropertyName("abriuPorta")] public bool DoorOpened { get; set; }

        // ----- exibição (bindings)
        [JsonIgnore] public string Title => string.IsNullOrWhiteSpace(Name) ? (Number.Length > 0 ? Number : "Interfone") : Name;
        [JsonIgnore]
        public string Detail
        {
            get
            {
                string what = Kind switch
                {
                    "perdida" => "Perdida",
                    "recusada" => "Recusada",
                    "feita" => "Feita",
                    _ => "Atendida"
                };
                if (Seconds > 0) what += " · " + FormatDuration(Seconds);
                if (DoorOpened) what += " · porta aberta";
                return what;
            }
        }
        [JsonIgnore]
        public string TimeText
        {
            get
            {
                var today = DateTime.Today;
                if (When.Date == today) return When.ToString("HH:mm");
                if (When.Date == today.AddDays(-1)) return "Ontem " + When.ToString("HH:mm");
                return When.ToString("dd/MM HH:mm");
            }
        }
        /// <summary>Ícone (Segoe Fluent Icons) por tipo.</summary>
        [JsonIgnore]
        public string Glyph => Kind switch
        {
            "perdida" => "",  // chamada perdida
            "recusada" => "",
            "feita" => "",    // telefone
            _ => ""           // chamada recebida
        };
        [JsonIgnore] public bool IsMissed => Kind == "perdida" || Kind == "recusada";

        public static string FormatDuration(int seconds)
            => seconds >= 3600 ? TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");
    }

    /// <summary>Histórico das chamadas (mais nova primeiro, máx. 200) em %AppData%\IntercomWin\historico.json. Só na thread da interface.</summary>
    internal sealed class CallHistory
    {
        const int Max = 200;
        static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public ObservableCollection<CallRecord> Items { get; } = new();
        /// <summary>Chamadas perdidas ainda não vistas (bolinha na bandeja).</summary>
        public int UnseenMissed { get; private set; }
        public event Action? Changed;

        static string FilePath => Path.Combine(Settings.Folder, "historico.json");

        public static CallHistory Load()
        {
            var h = new CallHistory();
            try
            {
                if (File.Exists(FilePath))
                {
                    var list = JsonSerializer.Deserialize<CallRecord[]>(File.ReadAllText(FilePath), Json) ?? Array.Empty<CallRecord>();
                    foreach (var r in list.Where(r => r != null).OrderByDescending(r => r.When).Take(Max)) h.Items.Add(r);
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            return h;
        }

        public void Add(CallRecord r)
        {
            Items.Insert(0, r);
            while (Items.Count > Max) Items.RemoveAt(Items.Count - 1);
            if (r.IsMissed) UnseenMissed++;
            Save();
            Changed?.Invoke();
        }

        public void MarkSeen()
        {
            if (UnseenMissed == 0) return;
            UnseenMissed = 0;
            Changed?.Invoke();
        }

        public void Clear()
        {
            Items.Clear();
            UnseenMissed = 0;
            Save();
            Changed?.Invoke();
        }

        void Save()
        {
            try
            {
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Items.ToArray(), Json));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Error(ex); }
        }
    }
}
