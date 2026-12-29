using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LanRelay
{
    public sealed class DeviceInfo
    {
        public string IP { get; set; }
        public int Active { get; set; }
        public long Downloaded { get; set; }
        public long Uploaded { get; set; }
        public DateTime LastSeen { get; set; }
        internal DeviceInfo Copy() { return (DeviceInfo)MemberwiseClone(); }
    }

    public sealed class RelayEvent
    {
        public DateTime Time { get; set; }
        public string IP { get; set; }
        public string Host { get; set; }
        public string Protocol { get; set; }
        public string Result { get; set; }
        public int Port { get; set; }
        internal RelayEvent Copy() { return (RelayEvent)MemberwiseClone(); }
    }

    // Both protocols go through the supplied HTTP proxy. Destination DNS and
    // routing stay upstream. No TLS interception or direct destination sockets.
    public sealed class Relay : IDisposable
    {
        const int EventLimit = 300, DeviceLimit = 512, MaxLinks = 256;
        readonly TcpListener listener;
        readonly LanOption lan;
        readonly string upstream;
        readonly int upstreamPort;
        readonly bool multi, loopbackOnly;
        readonly byte[] credentials;
        readonly object sync = new object();
        readonly HashSet<Link> links = new HashSet<Link>();
        readonly HashSet<string> blocked = new HashSet<string>();
        readonly Dictionary<string, AccessPolicy> overrides = new Dictionary<string, AccessPolicy>();
        readonly Dictionary<string, DeviceInfo> devices = new Dictionary<string, DeviceInfo>();
        readonly Queue<RelayEvent> events = new Queue<RelayEvent>();
        readonly Timer sweep;
        volatile bool stopped;
        long bytes, uploaded;
        int active;
        volatile string peer, notice, lastHost, blockedHost;
        volatile AccessPolicy policy;
        volatile bool failed;
        public long Bytes { get { return Interlocked.Read(ref bytes); } }
        public long Uploaded { get { return Interlocked.Read(ref uploaded); } }
        public int Active { get { return Volatile.Read(ref active); } }
        public string Peer { get { return peer; } }
        public string Notice { get { return notice; } }
        public string LastHost { get { return lastHost; } }
        public string BlockedHost { get { return blockedHost; } }
        public bool Failed { get { return failed; } }

        sealed class Link : IDisposable
        {
            internal readonly TcpClient Client;
            internal readonly TcpClient Remote = new TcpClient(AddressFamily.InterNetwork);
            internal readonly string IP;
            internal readonly bool Local;
            internal DeviceInfo Device;
            internal volatile int Last = Environment.TickCount;
            internal volatile bool Streaming, Revoked;
            internal string Host, Protocol;
            internal int Port;
            internal bool Tunnel, Counted;
            int closed;
            internal Link(TcpClient client, IPAddress ip, bool local)
            {
                Client = client;
                IP = ip.ToString();
                Local = local;
            }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                Client.Close();
                Remote.Close();
            }
        }

        public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
        public Relay(LanOption local, int port, string host, int proxyPort, string tablet, bool loopbackOnly = false,
                     AccessPolicy policy = null, bool multi = false, string username = "", string password = "",
                     Dictionary<string, AccessPolicy> devicePolicies = null, IEnumerable<string> blockedIPs = null)
        {
            if (local == null) throw new ArgumentNullException("local");
            if (String.IsNullOrWhiteSpace(host) || proxyPort < 1 || proxyPort > 65535)
                throw new ArgumentException("请设置可用的上游 HTTP 代理。");
            lan = local;
            upstream = host;
            upstreamPort = proxyPort;
            this.loopbackOnly = loopbackOnly;
            this.multi = multi;
            peer = multi || String.IsNullOrEmpty(tablet) ? "" : DeviceAddress(tablet);
            this.policy = policy ?? AccessPolicy.Create(AccessMode.All, "");
            if (!String.IsNullOrEmpty(username) || !String.IsNullOrEmpty(password))
            {
                if (String.IsNullOrEmpty(username) || String.IsNullOrEmpty(password) ||
                    username.Contains(":") || Regex.IsMatch(username + password, @"[\x00-\x1f\x7f]") ||
                    Encoding.UTF8.GetByteCount(username) > 255 || Encoding.UTF8.GetByteCount(password) > 255)
                    throw new ArgumentException("账号和密码须同时填写，各不超过 255 个 UTF-8 字节，账号不能包含冒号。");
                credentials = Encoding.UTF8.GetBytes(username + ":" + password);
            }
            // Copy initial state before exposing even the first socket.
            if (devicePolicies != null)
                foreach (var rule in devicePolicies)
                    if (rule.Value != null) overrides[DeviceAddress(rule.Key)] = rule.Value;
            if (blockedIPs != null)
                foreach (string ip in blockedIPs) blocked.Add(DeviceAddress(ip));
            listener = new TcpListener(loopbackOnly ? IPAddress.Loopback : lan.Address, port);
            listener.ExclusiveAddressUse = true;
            listener.Start(128);
            sweep = new Timer(CleanIdle, null, 5000, 5000);
            AcceptClients();
        }

        void CleanIdle(object ignored)
        {
            int now = Environment.TickCount;
            var expired = new List<Link>();
            lock (sync)
                foreach (Link link in links)
                    // Last may advance after the timer sampled now. A negative
                    // delta means fresh traffic, even across TickCount rollover.
                    if (unchecked(now - link.Last) > (link.Streaming ? 180000 : 15000))
                        expired.Add(link);
            foreach (var link in expired) link.Dispose();
        }

        public void Dispose()
        {
            List<Link> close;
            lock (sync)
            {
                if (stopped) return;
                stopped = true;
                close = new List<Link>(links);
                if (credentials != null) Array.Clear(credentials, 0, credentials.Length);
            }
            sweep.Dispose();
            listener.Stop();
            foreach (var link in close) link.Dispose();
        }

        async void AcceptClients()
        {
            try
            {
                while (!stopped)
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    IPEndPoint endpoint;
                    try { endpoint = client.Client.RemoteEndPoint as IPEndPoint; }
                    catch (SocketException) { client.Close(); continue; }
                    if (endpoint == null) { client.Close(); continue; }
                    IPAddress ip = endpoint.Address;
                    if (loopbackOnly ? !IPAddress.IsLoopback(ip) : !lan.IsLocalPeer(ip))
                    { client.Close(); continue; }
                    Link link;
                    lock (sync)
                    {
                        if (stopped || links.Count >= MaxLinks) { client.Close(); continue; }
                        link = new Link(client, ip, !loopbackOnly && ip.Equals(lan.Address));
                        links.Add(link);
                    }
                    Serve(link);
                }
            }
            catch (Exception)
            {
                if (!stopped) { notice = "连接已中断，请重新检测网络。"; failed = true; }
            }
        }

        static string DeviceAddress(string ip)
        {
            IPAddress address;
            if (!IPAddress.TryParse(ip, out address) || address.AddressFamily != AddressFamily.InterNetwork ||
                ip != address.ToString()) throw new ArgumentException("设备地址应为 IPv4。");
            return ip;
        }

        public DeviceInfo[] Devices()
        {
            lock (sync)
            {
                var result = new List<DeviceInfo>(devices.Count);
                foreach (var d in devices.Values) result.Add(d.Copy());
                result.Sort((a,b) => b.LastSeen.CompareTo(a.LastSeen));
                return result.ToArray();
            }
        }

        public RelayEvent[] Events()
        {
            lock (sync)
            {
                var result = new List<RelayEvent>(events.Count);
                foreach (var entry in events) result.Add(entry.Copy());
                return result.ToArray();
            }
        }

        public void ClearEvents() { lock (sync) events.Clear(); }

        // All mutable policy state, event metadata and device counters use sync.
        // A device rule overrides the global policy but never the device block.
        bool Permitted(Link link)
        {
            if (blocked.Contains(link.IP)) return false;
            if (!multi && !link.Local && peer.Length != 0 && peer != link.IP) return false;
            AccessPolicy device;
            if (!overrides.TryGetValue(link.IP, out device)) device = policy;
            return device.Allows(link.Host, link.Port, link.Tunnel);
        }

        List<Link> Revoke(string only)
        {
            var close = new List<Link>();
            foreach (Link link in links)
            {
                if (link.Host == null || link.Revoked || (only != null && only != link.IP)) continue;
                if (Permitted(link)) continue;
                link.Revoked = true;
                Record(link, "blocked");
                close.Add(link);
            }
            return close;
        }

        public void SetDevice(string ip, bool blocked, AccessPolicy policy)
        {
            ip = DeviceAddress(ip);
            List<Link> close;
            lock (sync)
            {
                if (blocked) this.blocked.Add(ip); else this.blocked.Remove(ip);
                if (policy == null) overrides.Remove(ip); else overrides[ip] = policy;
                close = Revoke(ip);
            }
            foreach (var link in close) link.Dispose();
        }

        public void SetPolicy(AccessPolicy next)
        {
            if (next == null) throw new ArgumentNullException("next");
            List<Link> close;
            lock (sync)
            {
                policy = next;
                notice = null;
                close = Revoke(null);
            }
            foreach (var link in close) link.Dispose();
        }

        // Keep only canonical destination names. No full URLs, raw errors,
        // headers, credentials or message bodies are kept in the event queue.
        void Record(Link link, string result)
        {
            if (link.Local) return;
            lock (sync)
            {
                if (stopped) return;
                var now = DateTime.Now;
                DeviceInfo device;
                if (!devices.TryGetValue(link.IP, out device))
                {
                    if (devices.Count >= DeviceLimit)
                    {
                        DeviceInfo oldest = null;
                        foreach (var candidate in devices.Values)
                            if (candidate.Active == 0 && (oldest == null || candidate.LastSeen < oldest.LastSeen))
                                oldest = candidate;
                        // DeviceLimit exceeds MaxLinks, so there is always an idle device.
                        if (oldest != null) devices.Remove(oldest.IP);
                    }
                    devices[link.IP] = device = new DeviceInfo { IP = link.IP };
                }
                device.LastSeen = now;
                link.Device = device;
                if (events.Count == EventLimit) events.Dequeue();
                events.Enqueue(new RelayEvent { Time = now, IP = link.IP, Host = link.Host ?? "",
                    Protocol = link.Protocol, Port = link.Port, Result = result });
            }
        }

        bool Admit(Link link, Request req)
        {
            lock (sync)
            {
                if (stopped) return false;
                if (req != null)
                {
                    link.Host = req.Host;
                    link.Port = req.Port;
                    link.Tunnel = req.Tunnel;
                    if (Permitted(link))
                    {
                        if (!link.Local && !multi && peer.Length == 0) peer = link.IP;
                        return true;
                    }
                    if (!link.Local)
                    {
                        blockedHost = req.Host;
                        notice = "已拦截 " + req.Host + "，请检查设备权限与放行规则。";
                    }
                }
                link.Revoked = true;
                Record(link, "blocked");
                return false;
            }
        }

        bool BeginTraffic(Link link)
        {
            lock (sync)
            {
                if (stopped || link.Revoked) return false;
                link.Streaming = true;
                link.Last = Environment.TickCount;
                if (!link.Local)
                {
                    Record(link, "allowed");
                    notice = null;
                    lastHost = link.Host;
                    link.Counted = true;
                    link.Device.Active++;
                    Interlocked.Increment(ref active);
                }
                return true;
            }
        }

        void Count(Link link, int amount, bool download)
        {
            link.Last = Environment.TickCount;
            if (link.Local) return;
            lock (sync)
            {
                if (download)
                {
                    Interlocked.Add(ref bytes, amount);
                    link.Device.Downloaded += amount;
                }
                else
                {
                    Interlocked.Add(ref uploaded, amount);
                    link.Device.Uploaded += amount;
                }
                link.Device.LastSeen = DateTime.Now;
            }
        }

        sealed class Header
        {
            internal string First;
            internal byte[] Data;
            internal int End, Count;
        }

        // Reads one bounded header while preserving any first packet of tunnel data.
        static async Task<Header> ReadHeader(NetworkStream stream, int first = -1)
        {
            byte[] buf = new byte[16384];
            int n = 0;
            if (first >= 0) buf[n++] = (byte)first;
            while (n < buf.Length)
            {
                int read = await stream.ReadAsync(buf, n, buf.Length - n).ConfigureAwait(false);
                if (read == 0) return null;
                int from = Math.Max(0, n - 3);
                n += read;
                for (int i = from; i <= n - 4; ++i)
                {
                    if (buf[i] != 13 || buf[i+1] != 10 || buf[i+2] != 13 || buf[i+3] != 10) continue;
                    int line = Array.IndexOf(buf, (byte)13, 0, i+1);
                    return new Header { First = Wire.GetString(buf, 0, line), Data = buf, End = i+4, Count = n };
                }
            }
            return null;
        }

        static Task Send(NetworkStream stream, string content)
        {
            var data = Encoding.ASCII.GetBytes(content);
            return stream.WriteAsync(data, 0, data.Length);
        }

        static Task Reject(NetworkStream stream, string reason)
        {
            return Send(stream, "HTTP/1.1 " + reason + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        }

        bool ValidCredentials(byte[] supplied)
        {
            if (supplied == null || supplied.Length != credentials.Length) return false;
            int diff = 0;
            for (int i = 0; i < supplied.Length; i++) diff |= credentials[i] ^ supplied[i];
            return diff == 0;
        }

        bool Authenticated(Header h)
        {
            if (credentials == null) return true;
            string[] lines = Wire.GetString(h.Data, 0, h.End - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
            bool found = false;
            for (int i = 1; i < lines.Length; i++)
            {
                const string prefix = "Proxy-Authorization:";
                if (!lines[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (found) return false;
                string field = lines[i].Substring(prefix.Length).Trim(' ', '\t');
                if (!field.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
                try
                {
                    byte[] raw = Convert.FromBase64String(field.Substring(6));
                    found = ValidCredentials(raw);
                    Array.Clear(raw, 0, raw.Length);
                    if (!found) return false;
                }
                catch (FormatException) { return false; }
            }
            return found;
        }

        static async Task<byte[]> ReadExactly(NetworkStream stream, int length)
        {
            byte[] data = new byte[length];
            int count = 0;
            while (count < length)
            {
                int read = await stream.ReadAsync(data, count, length - count).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                count += read;
            }
            return data;
        }

        static Task SocksReply(NetworkStream stream, byte code)
        {
            // The bound endpoint belongs to the HTTP proxy and is not available here.
            return stream.WriteAsync(new byte[] { 5, code, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 10);
        }

        // RFC 1928/1929. Read exact sizes so data sent directly after a CONNECT
        // remains available to the tunnel. Never resolve a destination locally.
        async Task<Request> SocksRequest(Link link, NetworkStream stream)
        {
            int count = (await ReadExactly(stream, 1).ConfigureAwait(false))[0];
            var methods = await ReadExactly(stream, count).ConfigureAwait(false);
            byte method = credentials == null ? (byte)0 : (byte)2;
            if (Array.IndexOf(methods, method) < 0)
            {
                Record(link, "auth");
                await stream.WriteAsync(new byte[] { 5, 255 }, 0, 2).ConfigureAwait(false);
                return null;
            }
            await stream.WriteAsync(new byte[] { 5, method }, 0, 2).ConfigureAwait(false);
            if (method == 2)
            {
                var fields = await ReadExactly(stream, 2).ConfigureAwait(false);
                bool ok = false;
                if (fields[0] == 1 && fields[1] != 0)
                {
                    var user = await ReadExactly(stream, fields[1]).ConfigureAwait(false);
                    int length = (await ReadExactly(stream, 1).ConfigureAwait(false))[0];
                    var pass = await ReadExactly(stream, length).ConfigureAwait(false);
                    var joined = new byte[user.Length + 1 + length];
                    Buffer.BlockCopy(user, 0, joined, 0, user.Length);
                    joined[user.Length] = (byte)':';
                    Buffer.BlockCopy(pass, 0, joined, user.Length + 1, length);
                    ok = length > 0 && Array.IndexOf(user, (byte)':') < 0 && ValidCredentials(joined);
                    Array.Clear(joined, 0, joined.Length);
                    Array.Clear(user, 0, user.Length);
                    Array.Clear(pass, 0, pass.Length);
                }
                if (!ok) Record(link, "auth");
                await stream.WriteAsync(new byte[] { 1, (byte)(ok ? 0 : 1) }, 0, 2).ConfigureAwait(false);
                if (!ok) return null;
            }

            var header = await ReadExactly(stream, 4).ConfigureAwait(false);
            byte error = 0;
            string value = null, host;
            if (header[0] != 5 || header[2] != 0) error = 1;
            else if (header[1] != 1) error = 7; // no BIND or UDP ASSOCIATE
            else if (header[3] == 1 || header[3] == 4)
            {
                byte[] ip = await ReadExactly(stream, header[3] == 1 ? 4 : 16).ConfigureAwait(false);
                value = new IPAddress(ip).ToString();
            }
            else if (header[3] == 3)
            {
                int length = (await ReadExactly(stream, 1).ConfigureAwait(false))[0];
                var bytes = await ReadExactly(stream, length).ConfigureAwait(false);
                try { value = new UTF8Encoding(false, true).GetString(bytes); }
                catch (DecoderFallbackException) { error = 8; }
            }
            else error = 8;

            if (error == 0 && AccessPolicy.TryNormalizeHost(value, out host))
            {
                byte[] port = await ReadExactly(stream, 2).ConfigureAwait(false);
                return new Request { Host = host, Port = (port[0] << 8) | port[1], Tunnel = true };
            }
            Record(link, "blocked");
            await SocksReply(stream, error == 0 ? (byte)8 : error).ConfigureAwait(false);
            return null;
        }

        sealed class Request
        {
            public string Host, Outgoing;
            public int Port;
            public long Length;
            public bool Tunnel, Expect;
        }

        static readonly Encoding Wire = Encoding.GetEncoding(28591);
        static string Authority(string host, int port)
        {
            return (host.Contains(":") ? "[" + host + "]" : host) + ":" + port;
        }

        static Request Parse(Header h)
        {
            var match = Regex.Match(h.First, @"\ACONNECT (\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9.-]{1,254}):([0-9]{1,5}) HTTP/1\.[01]\z");
            string host;
            if (match.Success)
            {
                if (!AccessPolicy.TryNormalizeHost(match.Groups[1].Value, out host)) return null;
                int port = Int32.Parse(match.Groups[2].Value);
                return new Request { Host = host, Port = port, Tunnel = true };
            }
            // Force connection close and a single unambiguous length. No additional
            // request on the same socket may skip destination checks.
            match = Regex.Match(h.First, @"\A(GET|POST|HEAD|PUT|DELETE|PATCH|OPTIONS) (http://[!-~]+) HTTP/1\.[01]\z");
            if (!match.Success) return null;
            string url = match.Groups[2].Value;
            Uri uri;
            if (url.Contains("\\") || url.Contains("#") || !Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                uri.Scheme != Uri.UriSchemeHttp || uri.UserInfo.Length != 0 ||
                !AccessPolicy.TryNormalizeHost(uri.Host.Trim('[',']'), out host)) return null;
            var req = new Request { Host = host, Port = uri.Port };
            string endpoint = Authority(host, req.Port);
            if (req.Port == 80) endpoint = endpoint.Substring(0, endpoint.Length - 3);
            var sb = new StringBuilder(match.Groups[1].Value + " http://" + endpoint + uri.PathAndQuery +
                                       " HTTP/1.1\r\nHost: " + endpoint + "\r\n");
            bool haveLength = false;
            string[] lines = Wire.GetString(h.Data, 0, h.End - 4).Split(new[]{"\r\n"}, StringSplitOptions.None);
            for (int i = 1; i < lines.Length; ++i)
            {
                string line = lines[i];
                int colon = line.IndexOf(':');
                if (colon <= 0 || !Regex.IsMatch(line.Substring(0, colon), @"\A[A-Za-z0-9!#$%&'*+.^_|~-]+\z") ||
                    Regex.IsMatch(line, @"[\x00-\x08\x0a-\x1f\x7f]")) return null;
                string name = line.Substring(0, colon).ToLowerInvariant();
                string value = line.Substring(colon + 1).Trim(' ', '\t');
                switch (name)
                {
                    case "transfer-encoding": case "upgrade": case "trailer": return null;
                    case "connection": case "proxy-connection": case "keep-alive": case "proxy-authorization":
                    case "host": case "te": continue;
                    case "expect":
                        if (!String.Equals(value, "100-continue", StringComparison.OrdinalIgnoreCase)) return null;
                        req.Expect = true; continue;
                    case "content-length":
                        if (haveLength || !Regex.IsMatch(value, @"\A[0-9]{1,19}\z") || !Int64.TryParse(value, out req.Length))
                            return null;
                        haveLength = true;
                        sb.Append("Content-Length: ").Append(req.Length).Append("\r\n");
                        continue;
                    default: sb.Append(line).Append("\r\n"); break;
                }
            }
            req.Outgoing = sb.Append("Connection: close\r\n\r\n").ToString();
            return req;
        }

        async Task SendBody(Link link, Request request, Header req, NetworkStream client, NetworkStream proxy)
        {
            long left = request.Length;
            int extra = (int)Math.Min(left, req.Count - req.End);
            if (extra > 0)
            {
                await proxy.WriteAsync(req.Data, req.End, extra).ConfigureAwait(false);
                Count(link, extra, false);
            }
            left -= extra;
            if (left == 0) return;
            byte[] block = new byte[65536];
            while (left > 0)
            {
                int read = await client.ReadAsync(block, 0, (int)Math.Min(left, block.Length)).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                await proxy.WriteAsync(block, 0, read).ConfigureAwait(false);
                Count(link, read, false);
                left -= read;
            }
        }

        async Task Handle(Link link, NetworkStream client)
        {
            var first = new byte[1];
            if (await client.ReadAsync(first, 0, 1).ConfigureAwait(false) == 0 || stopped) return;
            bool socks = first[0] == 5;
            Header request = null;
            Request target;
            if (socks)
            {
                link.Protocol = "SOCKS5";
                target = await SocksRequest(link, client).ConfigureAwait(false);
                if (target == null) return;
            }
            else
            {
                request = await ReadHeader(client, first[0]).ConfigureAwait(false);
                if (request == null) return;
                link.Protocol = request.First.StartsWith("CONNECT ", StringComparison.Ordinal) ? "HTTPS" : "HTTP";
                if (!Authenticated(request))
                {
                    Record(link, "auth");
                    await Send(client, "HTTP/1.1 407 Proxy Authentication Required\r\n" +
                        "Proxy-Authenticate: Basic realm=\"LanRelay\", charset=\"UTF-8\"\r\n" +
                        "Connection: close\r\nContent-Length: 0\r\n\r\n").ConfigureAwait(false);
                    return;
                }
                target = Parse(request);
                // The initial buffer may outlive the handshake during a long
                // tunnel. Erase the headers but retain any pipelined payload.
                Array.Clear(request.Data, 0, request.End);
            }

            if (!Admit(link, target))
            {
                if (socks) await SocksReply(client, 2).ConfigureAwait(false);
                else await Reject(client, "403 Forbidden").ConfigureAwait(false);
                return;
            }
            await link.Remote.ConnectAsync(upstream, upstreamPort).ConfigureAwait(false);
            if (stopped || link.Revoked) return;
            link.Remote.NoDelay = true;
            var remote = link.Remote.GetStream();

            if (target.Tunnel)
            {
                string authority = Authority(target.Host, target.Port);
                await Send(remote, "CONNECT " + authority + " HTTP/1.1\r\nHost: " + authority + "\r\n\r\n")
                    .ConfigureAwait(false);
                Header response = await ReadHeader(remote).ConfigureAwait(false);
                if (response == null || !Regex.IsMatch(response.First, @"\AHTTP/1\.[01] 2[0-9]{2}(?: |$)"))
                    throw new IOException("Upstream CONNECT rejected.");

                if (!BeginTraffic(link)) return;
                if (socks) await SocksReply(client, 0).ConfigureAwait(false);
                else await Send(client, "HTTP/1.1 200 Connection Established\r\n\r\n").ConfigureAwait(false);

                int downstream = response.Count - response.End;
                if (downstream > 0)
                {
                    await client.WriteAsync(response.Data, response.End, downstream).ConfigureAwait(false);
                    Count(link, downstream, true);
                }
                if (request != null && request.Count > request.End)
                {
                    int upstreamBytes = request.Count - request.End;
                    await remote.WriteAsync(request.Data, request.End, upstreamBytes).ConfigureAwait(false);
                    Count(link, upstreamBytes, false);
                }
            }
            else
            {
                var header = Wire.GetBytes(target.Outgoing);
                await remote.WriteAsync(header, 0, header.Length).ConfigureAwait(false);
                if (!BeginTraffic(link)) return;
                Count(link, header.Length, false);
                if (target.Expect && target.Length != 0)
                    await Send(client, "HTTP/1.1 100 Continue\r\n\r\n").ConfigureAwait(false);
            }

            Task download = Pump(link, remote, client, true);
            Task upload = target.Tunnel ? Pump(link, client, remote, false)
                : SendBody(link, target, request, client, remote);
            Task done = await Task.WhenAny(upload, download).ConfigureAwait(false);
            if (target.Tunnel || done == download || upload.IsFaulted || upload.IsCanceled) link.Dispose();
            await Task.WhenAll(download, upload).ConfigureAwait(false);
        }

        async void Serve(Link link)
        {
            try
            {
                link.Client.NoDelay = true;
                NetworkStream client = link.Client.GetStream();
                bool error = false;
                try { await Handle(link, client).ConfigureAwait(false); }
                catch (Exception) { error = true; }

                // Never inject HTTP error bytes into a channel that switched
                // protocols or was explicitly revoked by the user.
                if (error && !stopped && !link.Revoked && !link.Streaming && link.Host != null)
                {
                    Record(link, "failed");
                    if (!link.Local) notice = "上游代理未能连接目标，请检查网络与代理设置。";
                    if (link.Protocol == "SOCKS5") await SocksReply(client, 5).ConfigureAwait(false);
                    else await Reject(client, "502 Bad Gateway").ConfigureAwait(false);
                }
            }
            catch (Exception) { } // A peer may leave before its handshake completes.
            finally
            {
                link.Dispose();
                lock (sync)
                {
                    if (link.Counted)
                    {
                        link.Device.Active--;
                        link.Device.LastSeen = DateTime.Now;
                        Interlocked.Decrement(ref active);
                    }
                    links.Remove(link);
                }
            }
        }

        async Task Pump(Link link, NetworkStream src, NetworkStream dst, bool download)
        {
            byte[] buffer = new byte[65536];
            while (!stopped && !link.Revoked)
            {
                int n = await src.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (n == 0 || stopped || link.Revoked) break;
                await dst.WriteAsync(buffer, 0, n).ConfigureAwait(false);
                Count(link, n, download);
            }
        }
    }
}
