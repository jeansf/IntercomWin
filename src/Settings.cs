using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IntercomWin
{
    /// <summary>
    /// Configuração salva em %AppData%\IntercomWin\config.json (chaves em português).
    /// Valores de texto comparados como string em vários arquivos: <see cref="Mode"/> = "servidor" | "direto",
    /// <see cref="DtmfMethod"/> = "rfc2833" | "info", <see cref="VideoKind"/> = "nenhum" | "intelbras" | "rtsp".
    /// Senhas ficam criptografadas com o DPAPI (só este usuário, nesta máquina, consegue ler).
    /// </summary>
    internal sealed class Settings
    {
        // ----- conta SIP
        /// <summary>"servidor": registra como ramal num servidor SIP (central, Asterisk, CIP 850…).
        /// "direto": sem servidor, o porteiro liga direto para o IP deste computador (igual ao TVIP sem servidor SIP).</summary>
        [JsonPropertyName("modo")] public string Mode { get; set; } = "servidor";
        [JsonPropertyName("servidor")] public string Server { get; set; } = "";
        [JsonPropertyName("portaServidor")] public int ServerPort { get; set; } = 5060;
        /// <summary>Número do ramal (também é o usuário do registro, se <see cref="AuthUser"/> estiver vazio).</summary>
        [JsonPropertyName("ramal")] public string Extension { get; set; } = "";
        /// <summary>Usuário de autenticação, quando o servidor pede um diferente do ramal (opcional).</summary>
        [JsonPropertyName("usuarioAutenticacao")] public string AuthUser { get; set; } = "";
        [JsonPropertyName("senha")] public string PasswordProtected { get; set; } = "";
        [JsonPropertyName("nomeExibicao")] public string DisplayName { get; set; } = "Computador";
        /// <summary>Porta SIP local (UDP). No modo direto é para ela que o porteiro liga.</summary>
        [JsonPropertyName("portaLocal")] public int LocalPort { get; set; } = 5060;
        /// <summary>Tempo de registro pedido ao servidor, em segundos.</summary>
        [JsonPropertyName("validadeRegistro")] public int RegisterExpiry { get; set; } = 120;

        // ----- porteiro
        /// <summary>Sequência DTMF enviada durante a chamada para abrir a fechadura 1 (ex.: "#21#", "1"). Vazio = sem botão.</summary>
        [JsonPropertyName("codigoPorta1")] public string DoorCode1 { get; set; } = "1";
        [JsonPropertyName("nomePorta1")] public string DoorName1 { get; set; } = "Abrir porta";
        /// <summary>Segunda fechadura (portão), opcional.</summary>
        [JsonPropertyName("codigoPorta2")] public string DoorCode2 { get; set; } = "2";
        [JsonPropertyName("nomePorta2")] public string DoorName2 { get; set; } = "Abrir portão";
        /// <summary>"rfc2833" (evento RTP, o padrão dos porteiros) | "info" (SIP INFO, application/dtmf-relay).</summary>
        [JsonPropertyName("metodoDtmf")] public string DtmfMethod { get; set; } = "rfc2833";
        /// <summary>Desliga sozinho alguns segundos depois de abrir a porta.</summary>
        [JsonPropertyName("desligarAposAbrir")] public bool HangupAfterOpen { get; set; } = true;
        /// <summary>
        /// Botões de atalho (janela principal e bandeja): ligam para um ramal e, se <see cref="Shortcut.Digits"/>
        /// tiver algo, digitam esse código assim que atendem (ex.: ligar 00 e discar 1 = abrir a porta).
        /// Ausente no JSON = os padrões abaixo; lista vazia = sem atalhos.
        /// </summary>
        [JsonPropertyName("atalhos")] public List<Shortcut> Shortcuts { get; set; } = Shortcut.Defaults();

        // ----- vídeo do porteiro (RTSP, mostrado na chamada)
        [JsonPropertyName("videoTipo")] public string VideoKind { get; set; } = "nenhum";
        [JsonPropertyName("videoEndereco")] public string VideoHost { get; set; } = "";
        [JsonPropertyName("videoPorta")] public int VideoPort { get; set; } = 554;
        [JsonPropertyName("videoCanal")] public int VideoChannel { get; set; } = 1;
        [JsonPropertyName("videoUsuario")] public string VideoUser { get; set; } = "admin";
        [JsonPropertyName("videoSenha")] public string VideoPasswordProtected { get; set; } = "";
        [JsonPropertyName("videoUrl")] public string VideoUrl { get; set; } = "";

        // ----- áudio e aviso
        /// <summary>Nome do microfone (vazio = padrão do Windows).</summary>
        [JsonPropertyName("microfone")] public string Microphone { get; set; } = "";
        /// <summary>Nome do alto-falante da chamada e do toque (vazio = padrão do Windows).</summary>
        [JsonPropertyName("altoFalante")] public string Speaker { get; set; } = "";
        [JsonPropertyName("toque")] public bool Ring { get; set; } = true;
        [JsonPropertyName("volumeToque")] public int RingVolume { get; set; } = 80;
        /// <summary>Não perturbe: chamadas são recusadas (ficam no histórico como perdidas).</summary>
        [JsonPropertyName("naoPerturbe")] public bool DoNotDisturb { get; set; }

        /// <summary>"Últimas chamadas" aberto na janela principal (recolhido = janela mais baixa).</summary>
        [JsonPropertyName("historicoAberto")] public bool HistoryOpen { get; set; } = true;

        /// <summary>Ao abrir (e a cada 6 h) procura versão nova no GitHub e instala sozinho (só na cópia instalada pelo MSI; nunca durante uma chamada).</summary>
        [JsonPropertyName("atualizarAutomaticamente")] public bool AutoUpdate { get; set; } = true;

        [JsonIgnore]
        public string Password
        {
            get => Secret.Unprotect(PasswordProtected);
            set => PasswordProtected = Secret.Protect(value);
        }

        [JsonIgnore]
        public string VideoPassword
        {
            get => Secret.Unprotect(VideoPasswordProtected);
            set => VideoPasswordProtected = Secret.Protect(value);
        }

        public Settings Clone()
        {
            var c = (Settings)MemberwiseClone();
            c.Shortcuts = Shortcuts.ConvertAll(sc => sc.Clone());
            return c;
        }

        static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>Pasta de dados alternativa (modos --captura e --teste-chamada).</summary>
        public static string? FolderOverride { get; set; }

        public static string Folder
        {
            get
            {
                string dir = FolderOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IntercomWin");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        static string FilePath => Path.Combine(Folder, "config.json");

        public static Settings Load(out bool firstRun)
        {
            firstRun = !File.Exists(FilePath);
            if (firstRun) return new Settings();
            try
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
                s.Normalize();
                return s;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                return new Settings();
            }
        }

        public void Normalize()
        {
            if (Mode != "servidor" && Mode != "direto") Mode = "servidor";
            if (DtmfMethod != "rfc2833" && DtmfMethod != "info") DtmfMethod = "rfc2833";
            if (VideoKind != "nenhum" && VideoKind != "intelbras" && VideoKind != "rtsp") VideoKind = "nenhum";
            if (ServerPort is < 1 or > 65535) ServerPort = 5060;
            if (LocalPort is < 1 or > 65535) LocalPort = 5060;
            if (VideoPort is < 1 or > 65535) VideoPort = 554;
            if (VideoChannel < 1) VideoChannel = 1;
            RegisterExpiry = Math.Clamp(RegisterExpiry, 30, 3600);
            RingVolume = Math.Clamp(RingVolume, 0, 100);
            Server = (Server ?? "").Trim();
            Extension = (Extension ?? "").Trim();
            AuthUser = (AuthUser ?? "").Trim();
            PasswordProtected ??= "";
            DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? "Computador" : DisplayName.Trim();
            DoorCode1 = CleanDtmf(DoorCode1);
            DoorCode2 = CleanDtmf(DoorCode2);
            DoorName1 = string.IsNullOrWhiteSpace(DoorName1) ? "Abrir porta" : DoorName1.Trim();
            DoorName2 = string.IsNullOrWhiteSpace(DoorName2) ? "Abrir portão" : DoorName2.Trim();
            Shortcuts ??= new();
            Shortcuts.RemoveAll(sc => sc == null || string.IsNullOrWhiteSpace(sc.Number));
            foreach (var sc in Shortcuts) sc.Normalize();
            VideoHost = (VideoHost ?? "").Trim();
            VideoUser ??= "";
            VideoPasswordProtected ??= "";
            VideoUrl = (VideoUrl ?? "").Trim();
            Microphone ??= "";
            Speaker ??= "";
        }

        /// <summary>Mantém só o que dá para mandar por DTMF: 0-9, *, #, A-D.</summary>
        public static string CleanDtmf(string? code)
        {
            var sb = new StringBuilder();
            foreach (char ch in (code ?? "").ToUpperInvariant())
                if (char.IsDigit(ch) || ch == '*' || ch == '#' || (ch >= 'A' && ch <= 'D')) sb.Append(ch);
            return sb.ToString();
        }

        /// <summary>Tem o mínimo para ficar online (ramal + servidor, ou modo direto).</summary>
        [JsonIgnore]
        public bool IsConfigured => Mode == "direto" || (Server.Length > 0 && Extension.Length > 0);

        public void Save()
        {
            try
            {
                Normalize();
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Error(ex); }
        }
    }

    /// <summary>
    /// Atalho: liga para <see cref="Number"/> e, se houver <see cref="Digits"/>, digita o código (DTMF) quando
    /// atendem e trata como "porta aberta". <see cref="Icon"/> = "ligar" | "seguranca" | "porta" | "portao".
    /// </summary>
    internal sealed class Shortcut
    {
        [JsonPropertyName("nome")] public string Name { get; set; } = "";
        [JsonPropertyName("numero")] public string Number { get; set; } = "";
        [JsonPropertyName("digitos")] public string Digits { get; set; } = "";
        [JsonPropertyName("icone")] public string Icon { get; set; } = "ligar";

        public static readonly string[] Icons = { "ligar", "seguranca", "porta", "portao" };

        /// <summary>Padrões do condomínio: portaria 00, guarita 90; ligar 00 e discar 1/2 abre porta/portão.</summary>
        public static List<Shortcut> Defaults() => new()
        {
            new Shortcut { Name = "Portaria", Number = "00", Icon = "ligar" },
            new Shortcut { Name = "Guarita", Number = "90", Icon = "seguranca" },
            new Shortcut { Name = "Abrir porta", Number = "00", Digits = "1", Icon = "porta" },
            new Shortcut { Name = "Abrir portão", Number = "00", Digits = "2", Icon = "portao" },
        };

        public void Normalize()
        {
            Name = (Name ?? "").Trim();
            Number = (Number ?? "").Trim();
            Digits = Settings.CleanDtmf(Digits);
            if (Array.IndexOf(Icons, Icon) < 0) Icon = Digits.Length > 0 ? "porta" : "ligar";
            if (Name.Length == 0) Name = Digits.Length > 0 ? "Abrir" : "Ramal " + Number;
        }

        public Shortcut Clone() => (Shortcut)MemberwiseClone();

        /// <summary>Ícone (Segoe Fluent Icons).</summary>
        public static string Glyph(string icon) => icon switch
        {
            "seguranca" => "", // escudo
            "porta" => "",     // cadeado aberto
            "portao" => "",    // carro
            _ => ""            // telefone
        };

        [JsonIgnore] public string GlyphText => Glyph(Icon);
        /// <summary>Cor do ícone: verde para ligar, laranja para segurança, azul para abrir.</summary>
        [JsonIgnore] public string GlyphColor => Icon switch
        {
            "seguranca" => "#FFFF9F0A",
            "porta" or "portao" => "#FF4DA3FF",
            _ => "#FF30D158"
        };
        /// <summary>Linha de baixo do botão: "Ramal 00" ou "00 + tecla 1".</summary>
        [JsonIgnore] public string Detail => Digits.Length > 0 ? $"{Number} + tecla {Digits}" : "Ramal " + Number;
        [JsonIgnore] public bool IsOpener => Digits.Length > 0;
        [JsonIgnore] public string Tip => Digits.Length > 0
            ? $"Liga para {Number} e digita {Digits} quando atenderem"
            : $"Liga para {Number}";
    }

    /// <summary>Criptografia das senhas com o DPAPI do Windows (escopo do usuário atual).</summary>
    internal static class Secret
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("IntercomWin.v1");

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(data);
            }
            catch (Exception ex) { Log.Error(ex); return ""; }
        }

        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return "";
            try
            {
                byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(data);
            }
            catch (Exception ex) { Log.Error(ex); return ""; }
        }
    }

    internal static class Log
    {
        static readonly object Gate = new();

        public static void Info(string message) => Write("INFO", message);
        public static void Error(Exception ex) => Write("ERRO", ex.ToString());

        static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    string path = Path.Combine(Settings.Folder, "log.txt");
                    if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                    File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
                }
            }
            catch { /* sem log, sem drama */ }
        }
    }
}
