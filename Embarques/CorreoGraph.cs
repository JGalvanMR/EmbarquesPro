using System;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;

namespace Embarques
{
    /// <summary>
    /// Envio de correo por Microsoft Graph (Office 365) con la app Entra "CORREOS GAB".
    /// Reemplaza al SMTP de mail1.mrlucky.com.mx (ya no existe). Recibe el mismo MailMessage.
    /// El secreto esta en CorreoGraphSecreto.cs (no se sube a git, ver .gitignore).
    /// </summary>
    public static partial class CorreoGraph
    {
        const string TenantId = "d20460dd-675d-4b51-87cc-9d10f9175633";
        const string ClientId = "cb34f530-02fa-433c-ba86-5003f2442377";
        const string Dominio = "@mrlucky.com.mx";
        // Si el remitente no es de mrlucky.com.mx (p. ej. funtanet@grupou.mx) se envia desde este buzon
        const string RemitentePorDefecto = "sistemas@mrlucky.com.mx";

        static string _token;
        static DateTime _tokenExpira = DateTime.MinValue;

        public static void Enviar(MailMessage mensaje)
        {
            // .NET 4.0 no trae el enum Tls12; 3072 = TLS 1.2 (requiere .NET 4.5+ instalado en la PC)
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;

            string buzon = mensaje.From != null ? mensaje.From.Address : "";
            if (!buzon.EndsWith(Dominio, StringComparison.OrdinalIgnoreCase))
                buzon = RemitentePorDefecto;

            // Cuerpo: si el correo trae AlternateViews (imagenes incrustadas con LinkedResource, cid:...) se usa la vista HTML
            string cuerpo = mensaje.Body;
            bool esHtml = mensaje.IsBodyHtml;
            AlternateView vista = null;
            foreach (AlternateView v in mensaje.AlternateViews)
                if (v.ContentType != null && string.Equals(v.ContentType.MediaType, "text/html", StringComparison.OrdinalIgnoreCase)) { vista = v; break; }
            if (vista == null && mensaje.AlternateViews.Count > 0 && string.IsNullOrEmpty(cuerpo)) vista = mensaje.AlternateViews[0];
            if (vista != null)
            {
                if (vista.ContentStream.CanSeek) vista.ContentStream.Position = 0;
                Encoding enc = Encoding.UTF8;
                if (!string.IsNullOrEmpty(vista.ContentType.CharSet))
                    try { enc = Encoding.GetEncoding(vista.ContentType.CharSet); } catch (ArgumentException) { }
                cuerpo = new StreamReader(vista.ContentStream, enc).ReadToEnd();
                esHtml = string.Equals(vista.ContentType.MediaType, "text/html", StringComparison.OrdinalIgnoreCase);
            }

            // Sin "from" en el mensaje: Graph usa el buzon remitente (con un from distinto el correo se filtra)
            StringBuilder json = new StringBuilder();
            json.Append("{\"message\":{");
            json.Append("\"subject\":").Append(Texto(mensaje.Subject)).Append(',');
            json.Append("\"body\":{\"contentType\":\"").Append(esHtml ? "HTML" : "Text")
                .Append("\",\"content\":").Append(Texto(cuerpo)).Append("},");
            json.Append("\"toRecipients\":").Append(Lista(mensaje.To));
            if (mensaje.CC.Count > 0) json.Append(",\"ccRecipients\":").Append(Lista(mensaje.CC));
            if (mensaje.Bcc.Count > 0) json.Append(",\"bccRecipients\":").Append(Lista(mensaje.Bcc));
            int incrustadas = vista != null ? vista.LinkedResources.Count : 0;
            if (mensaje.Attachments.Count + incrustadas > 0)
            {
                json.Append(",\"attachments\":[");
                bool primero = true;
                foreach (Attachment a in mensaje.Attachments)
                {
                    if (!primero) json.Append(',');
                    primero = false;
                    json.Append("{\"@odata.type\":\"#microsoft.graph.fileAttachment\",\"name\":").Append(Texto(a.Name))
                        .Append(",\"contentBytes\":\"").Append(Base64(a.ContentStream)).Append("\"}");
                }
                if (vista != null)
                {
                    int n = 0;
                    foreach (LinkedResource lr in vista.LinkedResources)
                    {
                        n++;
                        if (!primero) json.Append(',');
                        primero = false;
                        string tipo = lr.ContentType != null ? lr.ContentType.MediaType : "application/octet-stream";
                        string nombre = lr.ContentType != null && !string.IsNullOrEmpty(lr.ContentType.Name) ? lr.ContentType.Name
                            : (string.IsNullOrEmpty(lr.ContentId) ? "imagen" + n : lr.ContentId) + Extension(tipo);
                        json.Append("{\"@odata.type\":\"#microsoft.graph.fileAttachment\",\"name\":").Append(Texto(nombre))
                            .Append(",\"contentType\":").Append(Texto(tipo))
                            .Append(",\"isInline\":true,\"contentId\":").Append(Texto(lr.ContentId))
                            .Append(",\"contentBytes\":\"").Append(Base64(lr.ContentStream)).Append("\"}");
                    }
                }
                json.Append(']');
            }
            json.Append("},\"saveToSentItems\":true}");

            using (WebClient wc = new WebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.Headers[HttpRequestHeader.Authorization] = "Bearer " + Token();
                wc.Headers[HttpRequestHeader.ContentType] = "application/json";
                try
                {
                    wc.UploadString("https://graph.microsoft.com/v1.0/users/" + Uri.EscapeDataString(buzon) + "/sendMail", json.ToString());
                }
                catch (WebException ex)
                {
                    if (ex.Response == null) throw;
                    using (StreamReader r = new StreamReader(ex.Response.GetResponseStream()))
                        throw new InvalidOperationException("Graph sendMail fallo: " + r.ReadToEnd(), ex);
                }
            }
        }

        static string Token()
        {
            if (_token != null && DateTime.UtcNow < _tokenExpira) return _token;
            string datos = "client_id=" + Uri.EscapeDataString(ClientId)
                         + "&client_secret=" + Uri.EscapeDataString(Secreto)
                         + "&scope=" + Uri.EscapeDataString("https://graph.microsoft.com/.default")
                         + "&grant_type=client_credentials";
            using (WebClient wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
                string resp = wc.UploadString("https://login.microsoftonline.com/" + TenantId + "/oauth2/v2.0/token", datos);
                _token = Regex.Match(resp, "\"access_token\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                Match exp = Regex.Match(resp, "\"expires_in\"\\s*:\\s*\"?(\\d+)");
                _tokenExpira = DateTime.UtcNow.AddSeconds((exp.Success ? int.Parse(exp.Groups[1].Value) : 3600) - 300);
                return _token;
            }
        }

        static string Base64(Stream s)
        {
            MemoryStream ms = new MemoryStream();
            if (s.CanSeek) s.Position = 0;
            s.CopyTo(ms);
            return Convert.ToBase64String(ms.ToArray());
        }

        static string Extension(string tipo)
        {
            switch ((tipo ?? "").ToLowerInvariant())
            {
                case "image/jpeg": return ".jpg";
                case "image/png": return ".png";
                case "image/gif": return ".gif";
                case "image/bmp": return ".bmp";
                default: return "";
            }
        }

        static string Lista(MailAddressCollection direcciones)
        {
            StringBuilder sb = new StringBuilder("[");
            for (int i = 0; i < direcciones.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"emailAddress\":{\"address\":").Append(Texto(direcciones[i].Address)).Append("}}");
            }
            return sb.Append(']').ToString();
        }

        static string Texto(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
