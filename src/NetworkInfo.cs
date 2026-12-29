using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LanRelay
{
    public sealed class LanOption
    {
        public IPAddress Address;
        public IPAddress Mask;
        public string Name;

        public string Display { get { return Name + "   ·   " + Address; } }

        private static bool IsPrivate(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] a = ip.GetAddressBytes();
            return a[0] == 10 || (a[0] == 172 && a[1] >= 16 && a[1] <= 31)
                || (a[0] == 192 && a[1] == 168);
        }

        private static uint Number(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        public bool IsLocalPeer(IPAddress ip)
        {
            if (!IsPrivate(Address) || Mask == null || Mask.AddressFamily != AddressFamily.InterNetwork)
                return false;
            uint mask = Number(Mask);
            uint hostBits = ~mask;
            // A LAN needs a contiguous subnet mask and usable, non-broadcast host addresses.
            if (mask == 0 || hostBits < 3 || (hostBits & (hostBits + 1)) != 0) return false;
            if (IPAddress.Loopback.Equals(ip)) return true;
            if (!IsPrivate(ip)) return false;
            uint peer = Number(ip);
            return (peer & mask) == (Number(Address) & mask)
                && (peer & hostBits) != 0 && (peer & hostBits) != hostBits;
        }
    }

    public static class NetworkInfo
    {
        private static readonly Regex VirtualAdapter = new Regex(
            @"\b(VPN|TUN|TAP|Wintun|Tunnel|Virtual|VirtualBox|VMware|vEthernet|Hyper-V|WireGuard|Tailscale|ZeroTier|OpenVPN|Hamachi|Docker|WSL|AnyConnect|Loopback|Wi-Fi Direct)\b|虚拟|隧道|环回",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static List<LanOption> GetLanOptions()
        {
            List<LanOption> primary = new List<LanOption>();
            List<LanOption> secondary = new List<LanOption>();
            HashSet<IPAddress> seen = new HashSet<IPAddress>();
            NetworkInterface[] adapters;
            try { adapters = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (NetworkInformationException) { return primary; }

            foreach (NetworkInterface nic in adapters)
            {
                try
                {
                    NetworkInterfaceType type = nic.NetworkInterfaceType;
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        (type != NetworkInterfaceType.Ethernet && type != NetworkInterfaceType.Wireless80211 &&
                         type != NetworkInterfaceType.GigabitEthernet && type != NetworkInterfaceType.FastEthernetFx &&
                         type != NetworkInterfaceType.FastEthernetT)) continue;
                    if (VirtualAdapter.IsMatch(nic.Name + " " + nic.Description)) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation item in props.UnicastAddresses)
                    {
                        if (item.Address.AddressFamily != AddressFamily.InterNetwork ||
                            item.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred) continue;
                        LanOption lan = new LanOption { Name = nic.Name, Address = item.Address, Mask = item.IPv4Mask };
                        if (!lan.IsLocalPeer(lan.Address) || !seen.Add(lan.Address)) continue;
                        bool routed = false;
                        foreach (GatewayIPAddressInformation gateway in props.GatewayAddresses)
                        {
                            if (lan.IsLocalPeer(gateway.Address)) { routed = true; break; }
                        }
                        (routed ? primary : secondary).Add(lan);
                    }
                }
                catch (NetworkInformationException) { } // The interface might have just disappeared.
            }
            primary.AddRange(secondary);
            return primary;
        }

        public static string DetectProxy()
        {
            string value;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
                {
                    if (key == null || !object.Equals(key.GetValue("ProxyEnable"), 1)) return "";
                    value = key.GetValue("ProxyServer") as string;
                }
            }
            catch (UnauthorizedAccessException) { return ""; }
            catch (System.Security.SecurityException) { return ""; }
            catch (System.IO.IOException) { return ""; }
            return ProxyFromSettings(value);
        }

        internal static string ProxyFromSettings(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "";
            // In Windows, "https=" selects a proxy for HTTPS destinations, not a TLS proxy.
            string fallback = "";
            foreach (string entry in value.Split(';'))
            {
                int split = entry.IndexOf('=');
                string protocol = split < 0 ? "" : entry.Substring(0, split).Trim().ToLowerInvariant();
                if (protocol != "" && protocol != "http" && protocol != "https") continue;
                if (split >= 0 && protocol == "") continue;
                string host;
                int port;
                if (!TryParseProxy(entry.Substring(split + 1), out host, out port)) continue;
                string endpoint = host + ":" + port.ToString(CultureInfo.InvariantCulture);
                if (protocol == "https") return endpoint;
                if (fallback == "") fallback = endpoint;
            }
            return fallback;
        }

        public static bool TryParseProxy(string text, out string host, out int port)
        {
            host = "";
            port = 0;
            if (String.IsNullOrWhiteSpace(text)) return false;
            string input = text.Trim();
            if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) input = input.Substring(7);
            int colon = input.IndexOf(':');
            if (colon < 1 || colon > 253 || input.Length - colon > 6) return false;
            string name = input.Substring(0, colon);
            string digits = input.Substring(colon + 1);
            int number;
            if (!Regex.IsMatch(digits, @"\A[0-9]{1,5}\z") ||
                !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number)
                || number < 1 || number > 65535) return false;
            IPAddress literal;
            if (IPAddress.TryParse(name, out literal))
            {
                if (literal.AddressFamily != AddressFamily.InterNetwork || literal.ToString() != name ||
                    literal.GetAddressBytes()[0] == 0 || literal.GetAddressBytes()[0] >= 224) return false;
            }
            else
            {
                if (Regex.IsMatch(name, @"\A[.0-9]+\z")) return false;
                foreach (string label in name.Split('.'))
                {
                    if (!Regex.IsMatch(label, @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z")) return false;
                }
                if (String.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)) name = "127.0.0.1";
            }
            host = name;
            port = number;
            return true;
        }
    }
}
