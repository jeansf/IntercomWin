using System;
using System.Text.RegularExpressions;

namespace IntercomWin
{
    /// <summary>Endereço de um fluxo: <see cref="Mrl"/> tem usuário e senha (nunca registrar no log); <see cref="Safe"/> não tem.</summary>
    internal sealed record StreamAddress(string Mrl, string User, string Password, string Safe, string Host, string[]? Options = null, string? Unavailable = null);

    /// <summary>
    /// Vídeo do porteiro mostrado durante a chamada. Os porteiros IP da Intelbras (XPE ... IP) são da família
    /// Dahua e entregam RTSP em /cam/realmonitor; outros modelos: endereço RTSP completo.
    /// O vídeo vem por RTSP (separado da chamada SIP, que só leva o áudio).
    /// </summary>
    internal static class DoorVideo
    {
        public static bool IsEnabled(Settings s) => s.VideoKind switch
        {
            "intelbras" => s.VideoHost.Length > 0,
            "rtsp" => s.VideoUrl.Length > 0,
            _ => false
        };

        /// <summary>Endereço do vídeo; high = qualidade principal (tela grande), senão a secundária (mais leve).</summary>
        public static StreamAddress Get(Settings s, bool high)
        {
            string user = s.VideoUser ?? "";
            string pass = s.VideoPassword;
            if (s.VideoKind == "intelbras")
            {
                string path = $"/cam/realmonitor?channel={s.VideoChannel}&subtype={(high ? 0 : 1)}";
                return Build(CleanHost(s.VideoHost), s.VideoPort, path, user, pass);
            }
            return FromUrl(s.VideoUrl, user, pass);
        }

        static StreamAddress Build(string host, int port, string path, string user, string pass)
        {
            string hostPort = (host.Contains(':') && !host.StartsWith("[") ? "[" + host + "]" : host) + ":" + port;
            string safe = "rtsp://" + hostPort + path;
            string mrl = user.Length > 0
                ? "rtsp://" + Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(pass) + "@" + hostPort + path
                : safe;
            return new StreamAddress(mrl, user, pass, safe, host);
        }

        /// <summary>RTSP genérico: usa o endereço como está; se houver usuário e o endereço não tiver credenciais, embute.</summary>
        static StreamAddress FromUrl(string url, string user, string pass)
        {
            url = (url ?? "").Trim();
            var m = Regex.Match(url, @"^(?<scheme>[a-zA-Z][a-zA-Z0-9+.-]*://)(?<auth>[^@/]*@)?(?<rest>.*)$");
            if (!m.Success) return new StreamAddress(url, user, pass, url, "");
            string scheme = m.Groups["scheme"].Value, rest = m.Groups["rest"].Value;
            string host = Regex.Match(rest, @"^\[?([^\]/:?]+)").Groups[1].Value;
            string safe = scheme + rest;
            string mrl = url;
            if (!m.Groups["auth"].Success && user.Length > 0)
                mrl = scheme + Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(pass) + "@" + rest;
            return new StreamAddress(mrl, user, pass, safe, host);
        }

        /// <summary>Aceita "http://192.168.1.50/", "192.168.1.50:80"… e devolve só o nome ou IP.</summary>
        public static string CleanHost(string raw)
        {
            string h = (raw ?? "").Trim();
            int scheme = h.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) h = h.Substring(scheme + 3);
            int at = h.LastIndexOf('@');
            if (at >= 0) h = h.Substring(at + 1);
            int slash = h.IndexOf('/');
            if (slash >= 0) h = h.Substring(0, slash);
            if (h.StartsWith("["))
            {
                int end = h.IndexOf(']');
                return end > 0 ? h.Substring(1, end - 1) : h.Trim('[', ']');
            }
            int colon = h.IndexOf(':');
            if (colon >= 0 && h.IndexOf(':', colon + 1) < 0) h = h.Substring(0, colon);
            return h;
        }
    }
}
