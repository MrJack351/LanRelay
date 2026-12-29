using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace LanRelay
{
    public enum AccessMode { Custom, All }

    // Immutable after creation. Swap the entire policy when the user applies changes.
    public sealed class AccessPolicy
    {
        readonly HashSet<string> rules = new HashSet<string>(StringComparer.Ordinal);
        public AccessMode Mode { get; private set; }
        public string RulesText { get; private set; }
        public int Count { get { return rules.Count; } }

        private AccessPolicy() { }

        public static AccessPolicy Create(AccessMode mode, string text)
        {
            if (!Enum.IsDefined(typeof(AccessMode), mode))
                throw new ArgumentException("请选择有效的放行模式。");
            var policy = new AccessPolicy { Mode = mode };
            var ordered = new List<string>();
            int index = 0;
            // Commas and semicolons inside a pasted URL belong to that URL.
            // Never save parts of its path or query as additional allowed hosts.
            foreach (Match token in Regex.Matches(text ?? "", @"(?i)https?://\S+|[^\s,，;；]+"))
            {
                string entry = token.Value;
                index++;
                string host;
                if (!TryReadRule(entry, out host))
                    throw new ArgumentException("第 " + index + " 项格式无效。请填域名、IP 或完整的 HTTP / HTTPS 网址。");
                if (policy.rules.Add(host)) ordered.Add(host);
            }
            if (mode == AccessMode.Custom && ordered.Count == 0)
                throw new ArgumentException("请至少填写一个要放行的域名或 IP 地址。");
            policy.RulesText = String.Join(Environment.NewLine, ordered);
            return policy;
        }

        static bool TryReadRule(string entry, out string host)
        {
            host = null;
            if (entry.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                entry.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // Extract the original authority so URI normalization cannot turn
                // abbreviated IPv4 addresses or backslashes into different hosts.
                if (entry.IndexOf('\\') >= 0) return false;
                string authority = entry.Substring(entry.IndexOf("://", StringComparison.Ordinal) + 3);
                int end = authority.IndexOfAny(new[] { '/', '?', '#' });
                if (end >= 0) authority = authority.Substring(0, end);
                if (authority.Length == 0 || authority.IndexOf('@') >= 0) return false;
                int colon = authority.LastIndexOf(':');
                if (colon > authority.LastIndexOf(']'))
                {
                    int port;
                    if (!Int32.TryParse(authority.Substring(colon + 1), NumberStyles.None,
                                        CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                        return false;
                    authority = authority.Substring(0, colon);
                }
                if (authority.IndexOf(':') >= 0 && !authority.StartsWith("[", StringComparison.Ordinal))
                    return false;
                return TryNormalizeHost(authority, out host);
            }

            bool wildcard = entry.StartsWith("*.", StringComparison.Ordinal);
            if (wildcard) entry = entry.Substring(2);
            if (!TryNormalizeHost(entry, out host)) return false;
            IPAddress address;
            return !wildcard || (host.Contains(".") && !IPAddress.TryParse(host, out address));
        }

        public static bool TryNormalizeHost(string value, out string host)
        {
            host = null;
            if (String.IsNullOrEmpty(value) || value.Length > 1024 ||
                Regex.IsMatch(value, @"[\s\p{Cc}*@%/\\?#]")) return false;

            bool bracketed = value[0] == '[' && value[value.Length - 1] == ']';
            if (bracketed) value = value.Substring(1, value.Length - 2);
            IPAddress address;
            if (bracketed || value.IndexOf(':') >= 0)
            {
                if (!Regex.IsMatch(value, @"\A[0-9a-fA-F:.]+\z") ||
                    !IPAddress.TryParse(value, out address) || address.AddressFamily != AddressFamily.InterNetworkV6)
                    return false;
                host = address.ToString().ToLowerInvariant();
                return true;
            }

            string ascii;
            try
            {
                var idn = new IdnMapping { UseStd3AsciiRules = true };
                ascii = idn.GetAscii(value).ToLowerInvariant();
                if (ascii.EndsWith(".", StringComparison.Ordinal)) ascii = ascii.Substring(0, ascii.Length - 1);
                if (ascii.Length == 0 || ascii.Length > 253) return false;
                if (ascii.Contains("xn--") && idn.GetAscii(idn.GetUnicode(ascii)).ToLowerInvariant() != ascii)
                    return false;
            }
            catch (ArgumentException) { return false; }

            if (IPAddress.TryParse(ascii, out address))
            {
                if (address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != ascii)
                    return false;
            }
            else
            {
                if (Regex.IsMatch(ascii, @"\A[0-9.]+\z")) return false;
                foreach (string label in ascii.Split('.'))
                    if (!Regex.IsMatch(label, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\z")) return false;
            }
            host = ascii;
            return true;
        }

        public bool Allows(string host, int port, bool tunnel)
        {
            string name;
            if (port < 1 || port > 65535 || !TryNormalizeHost(host, out name)) return false;
            if (Mode == AccessMode.All) return true;
            if (Mode != AccessMode.Custom) return false;
            if (rules.Contains(name)) return true;

            // IPs and single-label names are exact matches only. Search DNS label
            // boundaries, never raw string suffixes such as "notexample.com".
            IPAddress ip;
            if (IPAddress.TryParse(name, out ip)) return false;
            int last = name.LastIndexOf('.');
            for (int i = name.IndexOf('.'); i >= 0 && i < last; i = name.IndexOf('.', i + 1))
            {
                string suffix = name.Substring(i + 1);
                if (rules.Contains(suffix) && !IPAddress.TryParse(suffix, out ip)) return true;
            }
            return false;
        }
    }
}
