using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("LanRelay 局域网代理共享")]
[assembly: AssemblyProduct("LanRelay")]
[assembly: AssemblyDescription("供同一局域网设备使用的 HTTP 代理转发工具")]
[assembly: AssemblyVersion("1.2.0.0")]

namespace LanRelay
{
    sealed partial class AppUI
    {
        readonly Window w;
        readonly TextBox port, upstream, ip, user;
        readonly PasswordBox password;
        readonly TextBlock info, status;
        readonly Button toggle, test, refresh;
        readonly ComboBox lan;
        readonly CheckBox autoProxy, autoStart, multi, auth, autoCheck;
        readonly DispatcherTimer tick = new DispatcherTimer();
        readonly Stopwatch watch = Stopwatch.StartNew();
        Relay relay;
        GostCore core;
        bool starting, testing, closing, english, damaged;
        volatile bool addressChanged;
        long previous, previousUp, lastTick;
        double noteUntil;
        string manual = "", savedLan = "", activePage = "Overview", qrAddress = "";
        bool stateBad;
        static readonly string[] Pages = { "Overview", "Devices", "Logs", "Settings" };

        static readonly Dictionary<string,SolidColorBrush> palette = new Dictionary<string,SolidColorBrush>();
        static SolidColorBrush ColorOf(string hex)
        {
            SolidColorBrush brush;
            if (!palette.TryGetValue(hex,out brush))
            {
                brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
                brush.Freeze();
                palette[hex] = brush;
            }
            return brush;
        }
        TControl Get<TControl>(string name) where TControl: class { return (TControl)w.FindName(name); }
        LanOption Selected { get { return lan.SelectedItem as LanOption; } }
        string Endpoint { get { return Selected == null ? "" : Selected.Address + ":" + port.Text.Trim(); } }

        public AppUI()
        {
            w = Load("Main.xaml");
            Rect screen = SystemParameters.WorkArea;
            double factor = Math.Min(1, Math.Min((screen.Height - 12) / w.Height, (screen.Width - 8) / w.Width));
            w.MinHeight = Math.Min(w.MinHeight, screen.Height - 8);
            w.MinWidth = Math.Min(w.MinWidth, screen.Width - 6);
            w.Width = Math.Round(w.Width * factor);
            w.Height = Math.Round(w.Height * factor);
            lan = Get<ComboBox>("Lan");
            port = Get<TextBox>("Port");
            upstream = Get<TextBox>("Upstream");
            ip = Get<TextBox>("ClientIP");
            user = Get<TextBox>("User");
            password = Get<PasswordBox>("Password");
            info = Get<TextBlock>("Info");
            status = Get<TextBlock>("Status");
            toggle = Get<Button>("Toggle");
            test = Get<Button>("Test");
            refresh = Get<Button>("Refresh");
            autoStart = Get<CheckBox>("AutoStart");
            autoCheck = Get<CheckBox>("AutoCheck");
            autoProxy = Get<CheckBox>("AutoProxy");
            multi = Get<CheckBox>("Multi");
            auth = Get<CheckBox>("Auth");
            LoadSettings();
            SetupDesktop();
            SetupModes();
            SetupDevices();
            foreach (string name in Pages)
                Get<Button>("Nav" + name).Click += delegate { Navigate(name); };
            Get<Button>("Configure").Click += delegate { Navigate("Settings"); };
            Get<Button>("Manage").Click += delegate { Navigate("Devices"); };
            toggle.Click += delegate
            {
                if (relay == null) Start();
                else if (ConfirmStop()) Stop(T("共享已停止。", "Sharing stopped."), false);
            };
            test.Click += delegate { RunTests(); };
            refresh.Click += delegate
            {
                bool resume = relay != null;
                if (resume && !ConfirmStop()) return;
                if (resume) Stop("", false);
                Reload();
                if (resume) Start();
            };
            autoStart.Click += delegate { SaveSettings(); };
            autoCheck.Click += delegate { SaveSettings(); if (autoCheck.IsChecked == true) CheckVersion(false); };
            multi.Click += delegate { UpdateControls(); SaveSettings(); };
            auth.Click += delegate { UpdateControls(); SaveSettings(); };
            autoProxy.Click += delegate
            {
                if (autoProxy.IsChecked == true) manual = upstream.Text.Trim();
                SetProxy();
                SaveSettings();
            };
            lan.SelectionChanged += delegate { UpdateAddress(); };
            port.TextChanged += delegate { UpdateAddress(); };
            upstream.TextChanged += delegate { UpdateRoute(); };
            Get<Button>("Copy").Click += delegate
            {
                try { Clipboard.SetText(Endpoint); Note(T("已复制 ", "Copied ") + Endpoint, false, 4); }
                catch { Note(T("剪贴板忙，请手动输入。", "Clipboard busy. Copy the address manually."), true, 5); }
            };
            Reload();
            SetLanguage();
            tick.Interval = TimeSpan.FromMilliseconds(950);
            tick.Tick += delegate { Tick(); };
            NetworkChange.NetworkAddressChanged += AddressChanged;
            w.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (!ConfirmStop()) { e.Cancel = true; return; }
                closing = true;
                NetworkChange.NetworkAddressChanged -= AddressChanged;
                tick.Stop();
                SaveSettings();
                ShutdownNetwork();
                CloseTray();
            };
            w.Loaded += delegate
            {
                tick.Start();
                if (damaged) ReportDamaged();
                else if (autoStart.IsChecked == true) Start();
#if !PREVIEW
                if (!damaged && autoCheck.IsChecked == true) CheckVersion(false);
#endif
            };
        }

        void AddressChanged(object sender, EventArgs e) { addressChanged = true; }

        void Navigate(string name)
        {
            activePage = name;
            foreach (string page in Pages)
            {
                bool selected = page == name;
                Get<FrameworkElement>(page).Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                var b = Get<Button>("Nav" + page);
                b.Background = ColorOf(selected ? "#E1EBFF" : "#00FFFFFF");
                b.Foreground = ColorOf(selected ? "#154EC2" : "#48607D");
            }
            if (name == "Devices" || name == "Logs") RefreshLists(true);
        }

        void SetProxy()
        {
            upstream.Text = autoProxy.IsChecked == true ? NetworkInfo.DetectProxy() : manual;
            upstream.IsReadOnly = autoProxy.IsChecked == true || relay != null || starting;
        }

        void Reload()
        {
            if (Selected != null) savedLan = Selected.Name;
            var opts = NetworkInfo.GetLanOptions();
            lan.ItemsSource = opts;
            lan.SelectedItem = opts.Find(x => x.Name == savedLan) ?? (opts.Count == 0 ? null : opts[0]);
            SetProxy();
            UpdateAddress();
            UpdateControls();
            ShowRelayInfo();
        }

        void UpdateRoute()
        {
            var text = Get<TextBlock>("Route");
            text.Text = (Selected == null ? "—" : Selected.Name) + "   →   GOST   →   " +
                (upstream.Text.Length > 0 ? upstream.Text : T("未检测到代理", "No proxy detected"));
            text.ToolTip = text.Text;
        }

        void UpdateAddress()
        {
            UpdateRoute();
            int p;
            bool valid = Selected != null && Int32.TryParse(port.Text, out p) && p >= 1024 && p <= 65535;
            Get<TextBlock>("Address").Text = valid ? Endpoint : T("等待可用地址", "No address");
            Get<Button>("Copy").IsEnabled = valid;
            if (qrAddress != (valid ? Endpoint : ""))
            {
                qrAddress = valid ? Endpoint : "";
                try { Get<Image>("QRCode").Source = valid ? Extras.Qr(Endpoint) : null; }
                catch { Get<Image>("QRCode").Source = null; }
            }
            Get<Button>("ShowQR").Visibility = Get<Image>("QRCode").Source == null ? Visibility.Hidden : Visibility.Visible;
        }

        bool ConfirmStop()
        {
            if (relay == null || relay.Active == 0) return true;
            return MessageBox.Show(w, T("停止共享将中断正在传输的连接。确定停止吗？", "Stop sharing and interrupt active transfers?"),
                "LanRelay", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        void UpdateControls()
        {
            bool running = relay != null, editable = !running && !starting;
            lan.IsEnabled = autoProxy.IsEnabled = multi.IsEnabled = auth.IsEnabled = editable;
            port.IsReadOnly = !editable;
            ip.IsEnabled = editable && multi.IsChecked != true;
            user.IsEnabled = password.IsEnabled = editable && auth.IsChecked == true;
            upstream.IsReadOnly = !editable || autoProxy.IsChecked == true;
            toggle.IsEnabled = refresh.IsEnabled = !starting;
            test.IsEnabled = running && !testing;
            test.Content = testing ? T("正在测试…", "Testing…") : T("测试连接", "Test proxy");
            status.Text = running ? T("共享中","Sharing") : starting ? T("启动中","Starting") : T("未开启","Stopped");
            status.Foreground = ColorOf(running ? "#08644F" : "#53667E");
            Get<Border>("StatusBox").Background = ColorOf(running ? "#D9F5EA" : "#E5EAF2");
            Get<System.Windows.Shapes.Ellipse>("Dot").Fill = ColorOf(running ? "#059970" : "#7A899B");
            toggle.Content = running ? T("停止共享","Stop sharing") : starting ? T("正在启动…","Starting…") : T("开始共享","Start sharing");
            toggle.Background = ColorOf(running ? "#203858" : "#225DE0");
            Get<TextBlock>("SharingMode").Text = (multi.IsChecked == true ? T("多设备","Multiple devices") : T("单设备","Single device")) +
                "    ·    " + (auth.IsChecked == true ? T("需要密码","Password required") : T("无密码，仅限可信网络","No password. Trusted networks only."));
            RefreshTray();
        }

        void Display(string message, bool bad)
        {
            stateBad = bad;
            info.Text = message;
            info.ToolTip = message;
            info.Foreground = ColorOf(bad ? "#A53E12" : "#435F80");
        }

        void Note(string message, bool bad, int seconds)
        {
            noteUntil = watch.Elapsed.TotalSeconds + seconds;
            Display(message, bad);
        }

        static async Task<bool> CanConnect(string server, int p)
        {
            try
            {
                using (var c = new TcpClient(AddressFamily.InterNetwork))
                {
                    Task task = c.ConnectAsync(server, p);
                    if (await Task.WhenAny(task, Task.Delay(3500)) != task) return false;
                    await task;
                    return true;
                }
            }
            catch { return false; }
        }

        async void Start()
        {
            if (closing || starting || relay != null) return;
            if (damaged) { ReportDamaged(); return; }
            int p, proxyPort;
            string host;
            LanOption option = Selected;
            if (option == null) { Note(T("请连接 Wi-Fi 或网线后重新检测。","Connect to your network and detect again."),true,12); return; }
            if (!Int32.TryParse(port.Text, out p) || p < 1024 || p > 65535)
            { Note(T("共享端口范围为 1024 至 65535。","Choose a port from 1024 to 65535."),true,12); return; }
            port.Text = p.ToString();
            if (autoProxy.IsChecked == true) SetProxy();
            if (!NetworkInfo.TryParseProxy(upstream.Text, out host, out proxyPort))
            { Note(T("请开启系统代理，或到设置中填写 HTTP 代理地址。","Enable the system proxy or enter an HTTP proxy in Settings."),true,12); return; }
            if (p == proxyPort && host != "127.0.0.1")
            { Note(T("请为共享选择其他端口。","Choose a different sharing port."),true,12); return; }
            string pin = multi.IsChecked == true ? "" : ip.Text.Trim();
            if (pin.Length != 0 && !ValidPeer(pin))
            { Note(T("请填写同一子网的设备 IPv4 地址，或留空。","Use an IPv4 address on this subnet or leave it blank."),true,12); return; }
            string login = auth.IsChecked == true ? user.Text.Trim() : "";
            string secret = auth.IsChecked == true ? password.Password : "";
            if (auth.IsChecked == true && (String.IsNullOrWhiteSpace(login) || String.IsNullOrWhiteSpace(secret) ||
                login.Contains(":") || (login+secret).Any(Char.IsControl) ||
                Encoding.UTF8.GetByteCount(login) > 255 || Encoding.UTF8.GetByteCount(secret) > 255))
            {
                Navigate("Settings");
                Note(T("请填写用户名和密码，各不超过 255 字节。用户名不能含冒号。","Enter a username and password (max 255 bytes each). No colon in the username."),true,15);
                return;
            }
            starting = true;
            UpdateControls();
            noteUntil = 0;
            Display(T("检查上游代理，启动 GOST…","Checking the upstream proxy and starting GOST…"), false);
            GostCore pending = null;
            try
            {
                if (!await CanConnect(host, proxyPort))
                { Note(T("电脑代理无法连接，请检查系统代理和端口。","Cannot reach the upstream proxy. Check its address and port."), true, 15); return; }
                if (closing) return;
                pending = await Task.Run(() => GostCore.Start(host, proxyPort));
                if (closing) return;
#if PREVIEW
                bool loopback = true;
#else
                bool loopback = false;
#endif
                relay = new Relay(option, loopback ? 0 : p, "127.0.0.1", pending.Port, pin, loopback,
                    currentPolicy, multi.IsChecked == true, login, secret, devicePolicies, blocked);
                core = pending;
                pending = null;
                previous = previousUp = 0;
                lastTick = watch.ElapsedMilliseconds;
                Get<TextBlock>("Total").Text = "0 MiB";
                SaveSettings();
                ShowRelayInfo();
                RefreshLists(true);
            }
            catch (SocketException)
            { Note(T("共享端口不可用，请换一个端口再试。","Cannot bind to that port. Try another port."),true,15); }
            catch (Exception ex)
            {
                ShutdownNetwork();
                Note(T("启动失败。","Start failed. ") + ex.GetBaseException().Message,true,22);
            }
            finally
            {
                if (pending != null) pending.Dispose();
                starting = false;
                if (!closing) UpdateControls();
            }
        }

        void ShutdownNetwork()
        {
            if (relay != null) relay.Dispose();
            relay = null;
            if (core != null) core.Dispose();
            core = null;
        }

        void Stop(string message, bool bad)
        {
            ShutdownNetwork();
            testing = false;
            Get<TextBlock>("Client").Text = "0";
            Get<TextBlock>("Up").Text = Get<TextBlock>("Down").Text = "0 KiB/s";
            UpdateControls();
            RefreshLists(true);
            Note(message, bad, bad ? 20 : 5);
        }

        static string Size(double n, bool rate)
        {
            if (n < 1) return rate ? "0 KiB/s" : "0 MiB";
            string[] units = {"B","KiB","MiB","GiB","TiB"};
            int i = 0;
            while (n >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
            return n.ToString(n < 10 ? "0.00" : n < 100 ? "0.0" : "0") + " " + units[i] + (rate ? "/s" : "");
        }

        void Tick()
        {
            if (relay == null)
            {
                if (!starting && noteUntil > 0 && watch.Elapsed.TotalSeconds >= noteUntil) ShowRelayInfo();
                return;
            }
            if (!core.Running || relay.Failed)
            {
                Stop(T("GOST 或网络连接已中断，共享已停止。","GOST or the network stopped. Sharing is off."), true);
                return;
            }
            if (addressChanged)
            {
                addressChanged = false;
                var option = Selected;
                if (option == null || !NetworkInfo.GetLanOptions().Exists(x =>
                    x.Address.Equals(option.Address) && x.Mask.Equals(option.Mask) && x.Name == option.Name))
                {
                    Stop(T("网卡地址已变化，请重新检测。","Network address changed. Detect again."), true);
                    return;
                }
            }
            long now = watch.ElapsedMilliseconds, n = relay.Bytes, u = relay.Uploaded;
            double scale = 1000.0 / Math.Max(1, now - lastTick);
            Get<TextBlock>("Down").Text = Size((n - previous) * scale, true);
            Get<TextBlock>("Up").Text = Size((u - previousUp) * scale, true);
            var total = Get<TextBlock>("Total");
            total.Text = Size(n + u, false);
            total.ToolTip = "↓ " + Size(n,false) + "    ↑ " + Size(u,false);
            Get<TextBlock>("Client").Text = relay.Devices().Count(d => d.Active > 0).ToString();
            previous = n; previousUp = u; lastTick = now;
            RefreshLists(false);
            ShowRelayInfo();
        }

        void ShowRelayInfo()
        {
            if (watch.Elapsed.TotalSeconds < noteUntil) return;
            noteUntil = 0;
            if (damaged) { ReportDamaged(); return; }
            if (relay == null)
            {
                if (Selected == null) Display(T("没有可用网卡。请连接 Wi-Fi 或网线。","No adapter. Connect Wi-Fi or Ethernet."), true);
                else if (upstream.Text.Length == 0) Display(T("请开启系统代理或填写 HTTP 上游。","Enable the system proxy or enter an upstream."),true);
                else Display(T("已就绪，开启共享后可在设备上使用。","Ready. Start sharing to connect your devices."),false);
            }
            else if (relay.Active > 0)
                Display(T("活动连接  ", "Active connections  ") + relay.Active + "    ·    " + relay.LastHost, false);
            else if (relay.Notice != null)
                Display(english ? "Check Activity for recent denials or connection failures." : relay.Notice, true);
            else if (multi.IsChecked != true && !String.IsNullOrEmpty(relay.Peer))
                Display(T("已绑定  ", "Bound to  ") + relay.Peer + T("，停止后可更换设备。", ". Stop to change devices."), false);
            else Display(T("正在等待设备连接，请确认设备与电脑位于同一子网。","Waiting for a device on this subnet."), false);
        }

        static async Task<bool> CheckHost(string proxy, string name, string authHeader)
        {
            using (var c = new TcpClient(AddressFamily.InterNetwork))
            {
                using (var timer = new Timer(delegate(object _) { c.Close(); }, null, 11000, Timeout.Infinite))
                {
                    try
                    {
                        var uri = new Uri("http://" + proxy);
                        await c.ConnectAsync(uri.Host, uri.Port).ConfigureAwait(false);
                        var stream = c.GetStream();
                        string dest = name.Contains(":") ? "[" + name + "]" : name;
                        var bytes = Encoding.ASCII.GetBytes("CONNECT " + dest + ":443 HTTP/1.1\r\nHost: " + dest + ":443\r\n" + authHeader + "\r\n");
                        await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                        string header = "";
                        byte[] one = new byte[1];
                        while (!header.EndsWith("\r\n\r\n", StringComparison.Ordinal) && header.Length < 1024)
                        {
                            if (await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) != 1) return false;
                            header += (char)one[0];
                        }
                        if (!header.StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal)) return false;
                        using (var tls = new SslStream(stream, false))
                        {
                            await tls.AuthenticateAsClientAsync(name, null, System.Security.Authentication.SslProtocols.Tls12, false).ConfigureAwait(false);
                            return tls.IsAuthenticated;
                        }
                    }
                    catch { return false; }
                }
            }
        }

        async void RunTests()
        {
            Relay current = relay;
            if (current == null || testing) return;
            testing = true;
            UpdateControls();
            AccessPolicy original = currentPolicy;
#if PREVIEW
            string endpoint = "127.0.0.1:" + current.Port;
#else
            string endpoint = Endpoint;
#endif
            string header = auth.IsChecked != true ? "" : "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user.Text.Trim() + ":" + password.Password)) + "\r\n";
            Note(T("正在验证 HTTPS 连接…", "Testing HTTPS connectivity…"), false, 14);
            string[] sites = original.Mode == AccessMode.All
                ? new[] { "www.google.com", "github.com" }
                : original.RulesText.Split(new[]{'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            string first = sites[0];
            Task<bool> a = CheckHost(endpoint, first, header);
            Task<bool> b = sites.Length >= 2 ? CheckHost(endpoint, sites[1], header) : Task.FromResult(true);
            await Task.WhenAll(a, b);
            if (closing || relay != current) return;
            if (original == currentPolicy)
            {
                string result = first + (a.Result ? T(" 通过", " OK") : T(" 未通过", " failed"));
                if (sites.Length >= 2) result += "    ·    " + sites[1] + (b.Result ? T(" 通过", " OK") : T(" 未通过", " failed"));
                Note(T("本机测试    ", "Local test    ") + result, !(a.Result && b.Result), 20);
            }
            testing = false;
            UpdateControls();
        }

        [STAThread]
        public static void Main(string[] args)
        {
#if PREVIEW
            if (args.Length > 0) { Preview(args); return; }
#endif
            using (var singleton = new Mutex(false, @"Local\LanRelay_8a417"))
            {
                bool first;
                try { first = singleton.WaitOne(0); } catch (AbandonedMutexException) { first = true; }
                if (!first)
                {
                    MessageBox.Show("程序已在运行，请从系统托盘打开。\nLanRelay is already running. Check the tray.", "LanRelay 局域网代理共享");
                    return;
                }
                try
                {
                    var app = new Application();
                    var ui = new AppUI();
                    app.Run(ui.w);
                }
                catch (Exception ex) { MessageBox.Show("启动失败 / Startup failed. " + ex.GetBaseException().Message, "LanRelay 局域网代理共享"); }
                finally { singleton.ReleaseMutex(); }
            }
        }
    }
}
