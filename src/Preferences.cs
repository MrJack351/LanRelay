using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace LanRelay
{
    sealed class Preferences
    {
        public int Schema { get; set; }
        public string Port { get; set; }
        public string Adapter { get; set; }
        public string Upstream { get; set; }
        public string Pin { get; set; }
        public bool AutoProxy { get; set; }
        public bool AutoStart { get; set; }
        public bool Multi { get; set; }
        public bool Auth { get; set; }
        public string Login { get; set; }
        public string ProtectedPassword { get; set; }
        public bool English { get; set; }
        public bool AutoCheck { get; set; }
        public string Checked { get; set; }
        public string Mode { get; set; }
        public string Rules { get; set; }
        public Dictionary<string,string> Overrides { get; set; }
        public string[] Blocked { get; set; }

        public static string Protect(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            byte[] plain = Encoding.UTF8.GetBytes(value);
            try { return Convert.ToBase64String(ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(plain,0,plain.Length); }
        }

        public string Password()
        {
            if (String.IsNullOrEmpty(ProtectedPassword)) return "";
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedPassword),null,DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plain); }
            finally { Array.Clear(plain,0,plain.Length); }
        }

        public static Preferences Read(string file)
        {
            if (File.Exists(file))
            {
                var p = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(file));
                if (p == null || p.Schema != 2 || p.Blocked == null || p.Overrides == null ||
                    (p.Mode != "All" && p.Mode != "Custom")) throw new InvalidDataException();
                return p;
            }
            // Read the previous release without overwriting its files.
            var legacy = new Preferences { Schema = 2, Port = "18080", AutoProxy = true, AutoStart = true,
                AutoCheck = true, Mode = "All", Rules = "", Blocked = new string[0], Overrides = new Dictionary<string,string>() };
            string folder = Path.GetDirectoryName(file);
            string options = Path.Combine(folder,"options.txt"), rules = Path.Combine(folder,"rules.txt");
            if (File.Exists(options))
            {
                var s = File.ReadAllLines(options);
                if (s.Length != 6) throw new InvalidDataException();
                legacy.Port = s[0]; legacy.AutoProxy = s[1] != "manual"; legacy.Upstream = s[2];
                legacy.Pin = s[3]; legacy.AutoStart = s[4] != "no"; legacy.Adapter = s[5];
            }
            if (File.Exists(rules))
            {
                var s = File.ReadAllLines(rules);
                if (s.Length == 0 || (s[0] != "All" && s[0] != "Custom")) throw new InvalidDataException();
                legacy.Mode = s[0];
                legacy.Rules = String.Join(Environment.NewLine, s.Skip(1));
            }
            return legacy;
        }

        public void Save(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp,file,null);
                else File.Move(temp,file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    sealed partial class AppUI
    {
        readonly Dictionary<string,AccessPolicy> devicePolicies = new Dictionary<string,AccessPolicy>();
        readonly HashSet<string> blocked = new HashSet<string>();
        AccessPolicy currentPolicy = AccessPolicy.Create(AccessMode.All,"");
        string lastCheck = "";
#if PREVIEW
        static string settings = null;
#else
        static readonly string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                        "LanRelay","preferences-v2.json");
#endif

        void LoadSettings()
        {
            if (String.IsNullOrEmpty(settings)) return;
            try
            {
                var p = Preferences.Read(settings);
                english = p.English;
                port.Text = p.Port ?? "18080";
                ip.Text = p.Pin ?? "";
                autoProxy.IsChecked = p.AutoProxy;
                manual = p.Upstream ?? "";
                savedLan = p.Adapter ?? "";
                autoStart.IsChecked = p.AutoStart;
                autoCheck.IsChecked = p.AutoCheck;
                lastCheck = p.Checked ?? "";
                auth.IsChecked = p.Auth;
                multi.IsChecked = p.Multi;
                user.Text = p.Login ?? "";
                password.Password = p.Password();
                currentPolicy = AccessPolicy.Create(p.Mode == "All" ? AccessMode.All : AccessMode.Custom,p.Rules);
                foreach (string key in p.Overrides.Keys.Concat(p.Blocked))
                {
                    IPAddress addr;
                    if (!IPAddress.TryParse(key,out addr) || addr.AddressFamily != AddressFamily.InterNetwork ||
                        addr.ToString() != key) throw new InvalidDataException();
                }
                foreach (var item in p.Overrides)
                {
                    if (item.Value == null) throw new InvalidDataException();
                    devicePolicies[item.Key] = AccessPolicy.Create(item.Value == "" ? AccessMode.All : AccessMode.Custom, item.Value);
                }
                blocked.UnionWith(p.Blocked);
            }
            catch
            {
                damaged = true;
                autoStart.IsChecked = false;
                autoCheck.IsChecked = false;
            }
        }

        void ReportDamaged()
        {
            Display(T("配置损坏，已暂停共享。请关闭后备份并移走损坏的设置文件。",
                      "Invalid settings. Sharing is off. Close the app and move the damaged settings file."),true);
            info.ToolTip = settings;
        }

        bool SaveSettings()
        {
            if (String.IsNullOrEmpty(settings)) return true;
            if (damaged) { ReportDamaged(); return false; }
            try
            {
                string host; int portNumber;
                if (autoProxy.IsChecked != true) manual = upstream.Text.Trim();
                // Do not persist unsupported proxy URLs that may contain credentials.
                string storeProxy = NetworkInfo.TryParseProxy(manual,out host,out portNumber) ? host + ":" + portNumber : "";
                if (Selected != null) savedLan = Selected.Name;
                var p = new Preferences { Schema = 2, Adapter = savedLan, Port = port.Text.Trim(),
                    Upstream = storeProxy, Pin = ip.Text.Trim(), AutoProxy = autoProxy.IsChecked == true,
                    AutoStart = autoStart.IsChecked == true, AutoCheck = autoCheck.IsChecked == true,
                    English = english, Checked = lastCheck, Auth = auth.IsChecked == true, Multi = multi.IsChecked == true,
                    Login = user.Text.Trim(), ProtectedPassword = auth.IsChecked == true ? Preferences.Protect(password.Password) : "",
                    Mode = currentPolicy.Mode.ToString(), Rules = currentPolicy.RulesText,
                    Overrides = devicePolicies.ToDictionary(x=>x.Key, x=>x.Value.Mode == AccessMode.All ? "" : x.Value.RulesText),
                    Blocked = blocked.ToArray() };
                p.Save(settings);
                return true;
            }
            catch
            {
                Note(T("设置未能保存。请在下次启动时检查规则和认证。",
                       "Could not save settings. Check rules and authentication on the next launch."),true,20);
                return false;
            }
        }
    }
}
