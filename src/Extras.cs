using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace LanRelay
{
    public static class Extras
    {
        const string Latest = "https://api.github.com/repos/MrJack351/LanRelay/releases/latest";
        const string TagPage = "https://github.com/MrJack351/LanRelay/releases/tag/";

        public static string QrText(string endpoint)
        {
            // Only re-emit a validated IPv4 address and numeric port, never a proxy URI or credentials.
            string[] pair = (endpoint ?? "").Split(':');
            IPAddress address;
            ushort port;
            if (pair.Length != 2 || !IPAddress.TryParse(pair[0], out address) ||
                address.AddressFamily != AddressFamily.InterNetwork || pair[0] != address.ToString() ||
                !ushort.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port == 0)
                throw new ArgumentException("需要有效的 IPv4 地址和端口。", "endpoint");
            string value = address + ":" + port.ToString(CultureInfo.InvariantCulture);
            return "LanRelay\nHTTP: " + value + "\nSOCKS5: " + value;
        }

        // Load only the pinned embedded library. No DLL file is needed next to the executable.
        static class QrEncoder
        {
            static readonly MethodInfo Encode;
            static readonly object Level;

            static QrEncoder()
            {
                Assembly library;
                using (var stream = typeof(Extras).Assembly.GetManifestResourceStream("QRCoder.dll"))
                using (var buffer = new MemoryStream())
                {
                    if (stream == null) throw new InvalidDataException("缺少二维码组件。");
                    stream.CopyTo(buffer);
                    library = Assembly.Load(buffer.ToArray());
                }
                Type ecc = library.GetType("QRCoder.QRCodeGenerator+ECCLevel", true);
                Level = Enum.Parse(ecc, "M");
                Encode = library.GetType("QRCoder.PngByteQRCodeHelper", true).GetMethod("GetQRCode",
                    new[] { typeof(string), ecc, typeof(int), typeof(bool) });
            }

            internal static byte[] Png(string text)
            {
                return (byte[])Encode.Invoke(null, new object[] { text, Level, 8, true });
            }
        }

        public static BitmapSource Qr(string endpoint)
        {
            using (var stream = new MemoryStream(QrEncoder.Png(QrText(endpoint))))
            {
                var result = new BitmapImage();
                result.BeginInit();
                result.CacheOption = BitmapCacheOption.OnLoad;
                result.StreamSource = stream;
                result.EndInit();
                result.Freeze();
                return result;
            }
        }

        [DataContract]
        sealed class Release
        {
            [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
            [DataMember(Name = "html_url", IsRequired = true)] public string Page { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
        }

        internal static string NewerRelease(byte[] data, Version current)
        {
            Release release;
            using (var stream = new MemoryStream(data))
                release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
            if (release == null) throw new InvalidDataException("未找到发布信息。");
            if (release.Draft || release.Prerelease) return "";
            Version version;
            if (release.Tag == null || release.Tag.Length > 33 ||
                !Regex.IsMatch(release.Tag, @"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z") ||
                !Version.TryParse(release.Tag.Substring(1), out version) ||
                release.Page != TagPage + release.Tag)
                throw new InvalidDataException("GitHub 返回的版本号或发布地址无效。");
            var installed = new Version(current.Major, current.Minor, current.Build);
            return version > installed ? release.Tag : "";
        }

        public static async Task<string> CheckUpdateAsync()
        {
            Version current = typeof(Extras).Assembly.GetName().Version;
            using (var client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                Proxy = WebRequest.DefaultWebProxy,
                SslProtocols = SslProtocols.Tls12
            }))
            {
                client.Timeout = TimeSpan.FromSeconds(12);
                client.MaxResponseContentBufferSize = 1024 * 1024;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("LanRelay/" + current.ToString(3));
                client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                byte[] data = await client.GetByteArrayAsync(Latest).ConfigureAwait(false);
                return NewerRelease(data, current);
            }
        }
    }
}
