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
    // HTTP CONNECT and one plain HTTP request per connection. No TLS interception.
    public sealed class Relay : IDisposable
    {
        readonly TcpListener listener;
        readonly LanOption lan;
        readonly string upstream;
        readonly int upstreamPort;
        readonly object sync = new object();
        readonly HashSet<Link> links = new HashSet<Link>();
        readonly Timer sweep;
        volatile bool stopped;
        long bytes;
        int active;
        volatile string peer, notice, lastHost, blockedHost;
        volatile AccessPolicy policy;
        volatile bool failed;
        public long Bytes { get { return Interlocked.Read(ref bytes); } }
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
            internal volatile int Last = Environment.TickCount;
            internal volatile bool Streaming;
            internal string Host;
            internal int Port;
            internal bool Tunnel;
            internal Link(TcpClient client) { Client = client; }
            public void Dispose() { Client.Close(); Remote.Close(); }
        }

        public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
        public Relay(LanOption local, int port, string host, int proxyPort, string tablet, bool loopbackOnly = false,
                     AccessPolicy policy = null)
        {
            lan = local;
            upstream = host;
            upstreamPort = proxyPort;
            peer = tablet;
            this.policy = policy ?? AccessPolicy.Create(AccessMode.All, "");
            listener = new TcpListener(loopbackOnly ? IPAddress.Loopback : lan.Address, port);
            listener.ExclusiveAddressUse = true;
            listener.Start(72);
            sweep = new Timer(CleanIdle, null, 5000, 5000);
            AcceptClients();
        }

        void CleanIdle(object ignored)
        {
            int now = Environment.TickCount;
            lock (sync)
            {
                foreach (Link link in links)
                    if (unchecked((uint)(now - link.Last)) > (link.Streaming ? 180000U : 15000U))
                        link.Dispose();
            }
        }

        public void Dispose()
        {
            if (stopped) return;
            stopped = true;
            sweep.Dispose();
            listener.Stop();
            lock (sync) foreach (Link link in links) link.Dispose();
        }

        async void AcceptClients()
        {
            try
            {
                while (!stopped)
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    IPAddress ip = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                    if (!lan.IsLocalPeer(ip)) { client.Close(); continue; }
                    Link link;
                    lock (sync)
                    {
                        if (stopped || links.Count >= 64) { client.Close(); continue; }
                        link = new Link(client);
                        links.Add(link);
                    }
                    Serve(link, ip);
                }
            }
            catch (Exception)
            {
                if (!stopped) { notice = "连接已中断，请重新检测网络。"; failed = true; }
            }
        }

        public void SetPolicy(AccessPolicy next)
        {
            if (next == null) throw new ArgumentNullException("next");
            var close = new List<Link>();
            lock (sync)
            {
                policy = next;
                notice = null;
                foreach (var link in links)
                    if (link.Host != null && !next.Allows(link.Host, link.Port, link.Tunnel))
                        close.Add(link);
            }
            foreach (var link in close) link.Dispose();
        }

        sealed class Header
        {
            internal string First;
            internal byte[] Data;
            internal int End, Count;
        }

        // Reads one bounded header while preserving any first packet of tunnel data.
        static async Task<Header> ReadHeader(NetworkStream stream)
        {
            byte[] buf = new byte[16384];
            int n = 0;
            while (n < buf.Length)
            {
                int read = await stream.ReadAsync(buf, n, buf.Length - n).ConfigureAwait(false);
                if (read == 0) return null; // the installer's empty TCP probe
                int from = Math.Max(0, n - 3);
                n += read;
                for (int i = from; i <= n - 4; ++i)
                {
                    if (buf[i] != 13 || buf[i+1] != 10 || buf[i+2] != 13 || buf[i+3] != 10) continue;
                    int line = Array.IndexOf(buf, (byte)13, 0, i+1);
                    return new Header { First = Encoding.ASCII.GetString(buf, 0, line), Data = buf, End = i+4, Count = n };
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
                string value = match.Groups[1].Value;
                if (value.StartsWith("[")) value = value.Substring(1, value.Length - 2);
                if (!AccessPolicy.TryNormalizeHost(value, out host)) return null;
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

        static async Task SendBody(Link link, Request request, Header req, NetworkStream client, NetworkStream proxy)
        {
            long left = request.Length;
            int extra = (int)Math.Min(left, req.Count - req.End);
            if (extra > 0) await proxy.WriteAsync(req.Data, req.End, extra).ConfigureAwait(false);
            left -= extra;
            if (left == 0) return;
            byte[] block = new byte[65536];
            while (left > 0)
            {
                int read = await client.ReadAsync(block, 0, (int)Math.Min(left, block.Length)).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                await proxy.WriteAsync(block, 0, read).ConfigureAwait(false);
                link.Last = Environment.TickCount;
                left -= read;
            }
        }

        async void Serve(Link link, IPAddress ip)
        {
            bool counted = false, local = ip.Equals(lan.Address);
            NetworkStream downstream = null;
            bool committed = false;
            try
            {
                link.Client.NoDelay = true;
                downstream = link.Client.GetStream();
                Header req = await ReadHeader(downstream).ConfigureAwait(false);
                if (req == null || stopped) return;
                Request target = Parse(req);
                bool allowed = false;
                string source = ip.ToString();
                lock (sync)
                {
                    if (!local && !String.IsNullOrEmpty(peer) && peer != source)
                        notice = "另一台设备已绑定。需要切换设备时，请停止后重新共享。";
                    else if (target != null && policy.Allows(target.Host, target.Port, target.Tunnel))
                    {
                        if (!local && String.IsNullOrEmpty(peer)) peer = source;
                        link.Host = target.Host;
                        link.Port = target.Port;
                        link.Tunnel = target.Tunnel;
                        allowed = true;
                    }
                    else if (target != null)
                    {
                        blockedHost = target.Host;
                        notice = "已拦截 " + target.Host + "，可点「指定放行」添加。";
                    }
                }
                if (!allowed)
                {
                    await Reject(downstream, "403 Forbidden").ConfigureAwait(false);
                    return;
                }
                string host = target.Host;
                await link.Remote.ConnectAsync(upstream, upstreamPort).ConfigureAwait(false);
                link.Remote.NoDelay = true;
                NetworkStream remote = link.Remote.GetStream();
                if (target.Tunnel)
                {
                    string destination = Authority(host, target.Port);
                    await Send(remote, "CONNECT " + destination + " HTTP/1.1\r\nHost: " + destination + "\r\n\r\n").ConfigureAwait(false);
                    Header response = await ReadHeader(remote).ConfigureAwait(false);
                    if (response == null || !Regex.IsMatch(response.First, @"\AHTTP/1\.[01] 200(?: |$)"))
                    {
                        if (!local) notice = "电脑代理未能连接 " + host + "，请检查节点或规则。";
                        await Reject(downstream, "502 Bad Gateway").ConfigureAwait(false);
                        return;
                    }
                    committed = true;
                    await Send(downstream, "HTTP/1.1 200 Connection Established\r\n\r\n").ConfigureAwait(false);
                    if (response.Count > response.End)
                        await downstream.WriteAsync(response.Data, response.End, response.Count-response.End).ConfigureAwait(false);
                    if (req.Count > req.End)
                        await remote.WriteAsync(req.Data, req.End, req.Count-req.End).ConfigureAwait(false);
                }
                else
                {
                    byte[] header = Wire.GetBytes(target.Outgoing);
                    await remote.WriteAsync(header, 0, header.Length).ConfigureAwait(false);
                    if (target.Expect && target.Length != 0)
                        await Send(downstream, "HTTP/1.1 100 Continue\r\n\r\n").ConfigureAwait(false);
                    committed = true;
                }
                link.Last = Environment.TickCount;
                link.Streaming = true;
                if (!local)
                {
                    notice = null;
                    lastHost = host;
                    counted = true;
                    Interlocked.Increment(ref active);
                }
                Task download = Pump(link, remote, downstream, !local);
                Task upload = target.Tunnel ? Pump(link, downstream, remote, false)
                    : SendBody(link, target, req, downstream, remote);
                Task done = await Task.WhenAny(upload, download).ConfigureAwait(false);
                if (target.Tunnel || done == download || upload.IsFaulted || upload.IsCanceled) link.Dispose();
                await Task.WhenAll(download, upload).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (!committed && !stopped && downstream != null && link.Host != null)
                {
                    if (!local && peer == ip.ToString() && policy.Allows(link.Host, link.Port, link.Tunnel))
                        notice = "电脑代理无响应，请检查代理软件是否在运行。";
                    try
                    {
                        byte[] err = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        downstream.WriteTimeout = 1000;
                        downstream.Write(err, 0, err.Length);
                    }
                    catch { }
                }
            }
            finally
            {
                link.Dispose();
                if (counted) Interlocked.Decrement(ref active);
                lock (sync) links.Remove(link);
            }
        }

        async Task Pump(Link link, NetworkStream src, NetworkStream dst, bool download)
        {
            byte[] buffer = new byte[65536];
            while (!stopped)
            {
                int n = await src.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (n == 0) break;
                await dst.WriteAsync(buffer, 0, n).ConfigureAwait(false);
                link.Last = Environment.TickCount;
                if (download) Interlocked.Add(ref bytes, n);
            }
        }
    }
}
