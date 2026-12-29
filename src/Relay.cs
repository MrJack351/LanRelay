using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PadRelay
{
    // This listener only forwards CONNECT tunnels. No TLS interception, URL or file logging.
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
        volatile string peer, notice, lastHost;
        volatile bool failed;
        public long Bytes { get { return Interlocked.Read(ref bytes); } }
        public int Active { get { return Volatile.Read(ref active); } }
        public string Peer { get { return peer; } }
        public string Notice { get { return notice; } }
        public string LastHost { get { return lastHost; } }
        public bool Failed { get { return failed; } }

        sealed class Link : IDisposable
        {
            internal readonly TcpClient Client;
            internal readonly TcpClient Remote = new TcpClient(AddressFamily.InterNetwork);
            internal volatile int Last = Environment.TickCount;
            internal volatile bool Streaming;
            internal Link(TcpClient client) { Client = client; }
            public void Dispose() { Client.Close(); Remote.Close(); }
        }

        public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
        public Relay(LanOption local, int port, string host, int proxyPort, string tablet, bool loopbackOnly = false)
        {
            lan = local;
            upstream = host;
            upstreamPort = proxyPort;
            peer = tablet;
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

        internal static bool Allowed(string host)
        {
            if (host.Length > 253 || !Regex.IsMatch(host, @"\A[a-z0-9-]+(?:\.[a-z0-9-]+)+\z")) return false;
            return host == "github.com" || host == "api.github.com"
                || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal)
                || host.EndsWith(".github.com", StringComparison.Ordinal)
                || host == "apple.com" || host.EndsWith(".apple.com", StringComparison.Ordinal)
                || host == "cdn-apple.com" || host.EndsWith(".cdn-apple.com", StringComparison.Ordinal);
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
                Match match = Regex.Match(req.First, @"\ACONNECT ([A-Za-z0-9.-]{1,253}):443 HTTP/1\.[01]\z");
                string host = match.Groups[1].Value.ToLowerInvariant();
                if (!match.Success || !Allowed(host))
                {
                    if (!local && peer == ip.ToString()) notice = "已拦截更新范围以外的请求。";
                    await Reject(downstream, "403 Forbidden").ConfigureAwait(false);
                    return;
                }
                if (!local)
                {
                    lock (sync) if (String.IsNullOrEmpty(peer)) peer = ip.ToString();
                    if (peer != ip.ToString())
                    {
                        notice = "已限制其他设备。若平板地址已变，请停止后重新开启。";
                        await Reject(downstream, "403 Forbidden").ConfigureAwait(false);
                        return;
                    }
                }

                await link.Remote.ConnectAsync(upstream, upstreamPort).ConfigureAwait(false);
                link.Remote.NoDelay = true;
                NetworkStream remote = link.Remote.GetStream();
                string destination = host + ":443";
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
                Task upload = Pump(link, downstream, remote, false);
                await Task.WhenAny(upload, download).ConfigureAwait(false);
                link.Dispose();
                await Task.WhenAll(download, upload).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (!committed && !stopped && downstream != null)
                {
                    if (!local && peer == ip.ToString()) notice = "电脑代理无响应，请检查代理软件是否在运行。";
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
