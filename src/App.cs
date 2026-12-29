using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Reflection;
using System.Runtime.InteropServices;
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
[assembly: AssemblyVersion("1.1.0.0")]

namespace LanRelay
{
    sealed partial class AppUI
    {
        readonly Window w;
        readonly TextBox port, upstream, ip;
        readonly TextBlock client, speed, total, address, info, status;
        readonly Button toggle, test, refresh, copy;
        readonly CheckBox autoProxy, autoStart;
        readonly ComboBox lan;
        readonly DispatcherTimer tick = new DispatcherTimer();
        readonly Stopwatch watch = Stopwatch.StartNew();
        readonly string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                  "LanRelay", "options.txt");
        Relay relay;
        bool starting, testing, closing;
        volatile bool addressChanged;
        long previous, lastTick;
        volatile string testNote;
        int noteUntil;
        bool testBad;
        string savedLan = "", manual = "";
        string stateInfo = "";
        bool stateBad;

        static SolidColorBrush ColorOf(string hex) { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex); }

        static Window Load(string file)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(file))
                return (Window)XamlReader.Load(s);
        }

        T Get<T>(string name) where T: class { return (T)w.FindName(name); }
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
            client = Get<TextBlock>("Client");
            speed = Get<TextBlock>("Speed");
            total = Get<TextBlock>("Total");
            address = Get<TextBlock>("Address");
            info = Get<TextBlock>("Info");
            status = Get<TextBlock>("Status");
            toggle = Get<Button>("Toggle");
            test = Get<Button>("Test");
            refresh = Get<Button>("Refresh");
            copy = Get<Button>("Copy");
            autoStart = Get<CheckBox>("AutoStart");
            autoProxy = Get<CheckBox>("AutoProxy");
            LoadSettings();
            SetupModes();
            Reload();
            toggle.Click += delegate
            {
                if (relay == null) Start();
                else if (ConfirmStop()) Stop("共享已停止。可以调整网卡、端口和代理设置。", false);
            };
            test.Click += delegate { RunTests(); };
            Get<Button>("Help").Click += delegate { Help(); };
            refresh.Click += delegate
            {
                bool resume = relay != null;
                if (resume && !ConfirmStop()) return;
                if (resume) Stop("", false);
                Reload();
                if (resume) Start();
            };
            autoStart.Click += delegate { SaveSettings(); };
            autoProxy.Click += delegate
            {
                if (autoProxy.IsChecked == true) manual = upstream.Text.Trim();
                SetProxy();
                SaveSettings();
            };
            lan.SelectionChanged += delegate { UpdateAddress(); };
            port.TextChanged += delegate { UpdateAddress(); };
            copy.Click += delegate
            {
                try { Clipboard.SetText(Endpoint); Note("已复制 " + Endpoint + "。请在设备上填写相同地址。", false, 4); }
                catch { Note("剪贴板正忙，请直接输入上方的地址。", true, 4); }
            };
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
                if (relay != null) relay.Dispose();
            };
            w.Loaded += delegate
            {
                tick.Start();
                if (invalidRules) Display(ModeSummary(), true);
                else if (autoStart.IsChecked == true) Start();
            };
        }

        void AddressChanged(object sender, EventArgs e) { addressChanged = true; }

        void Help()
        {
            var help = Load("Help.xaml");
            help.Owner = w;
            help.MaxHeight = SystemParameters.WorkArea.Height - 12;
            GetHelpText(help, relay == null ? "请先开启共享" : Endpoint);
            ((Button)help.FindName("CloseHelp")).Click += delegate { help.Close(); };
            help.ShowDialog();
        }

        static void GetHelpText(Window help, string s) { ((TextBlock)help.FindName("ActualAddress")).Text = s; }

        void LoadSettings()
        {
#if PREVIEW
            return;
#else
            try
            {
                var s = File.ReadAllLines(settings);
                if (s.Length != 6) return;
                int n; IPAddress addr;
                if (Int32.TryParse(s[0], out n) && n >= 1024 && n <= 65535) port.Text = n.ToString();
                autoProxy.IsChecked = s[1] != "manual";
                string host; int p;
                if (NetworkInfo.TryParseProxy(s[2], out host, out p)) manual = host + ":" + p;
                if (IPAddress.TryParse(s[3], out addr) && addr.ToString() == s[3]) ip.Text = s[3];
                autoStart.IsChecked = s[4] != "no";
                savedLan = s[5];
            }
            catch { }
#endif
        }

        void SaveSettings()
        {
#if PREVIEW
            return;
#else
            try
            {
                string host; int n;
                if (autoProxy.IsChecked != true && NetworkInfo.TryParseProxy(upstream.Text, out host, out n))
                    manual = host + ":" + n;
                if (Selected != null) savedLan = Selected.Name;
                Directory.CreateDirectory(Path.GetDirectoryName(settings));
                File.WriteAllLines(settings, new[] {port.Text.Trim(), autoProxy.IsChecked == true ? "auto" : "manual",
                    manual, ip.Text.Trim(), autoStart.IsChecked == true ? "yes" : "no", savedLan});
            }
            catch { Note("本次设置无法保存，下次请重新选择。", true, 6); }
#endif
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
            if (Selected == null) Display("未找到局域网 IPv4 地址。请连接 Wi-Fi 或网线后重新检测。", true);
            else if (upstream.Text == "") Display("未检测到系统代理。请打开代理软件，或取消勾选后填写 HTTP 代理。", true);
            else Display("局域网与电脑代理已就绪。开启共享后，设备即可使用上方地址。", false);
        }

        void UpdateAddress()
        {
            address.Text = Selected == null ? "等待网络连接" : Endpoint;
            copy.IsEnabled = Selected != null && port.Text.Length > 0;
        }

        bool ConfirmStop()
        {
            if (relay == null || relay.Active == 0) return true;
            return MessageBox.Show(w, "设备仍有连接，停止共享会中断当前传输。确定停止吗？", "停止共享",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        void UpdateControls()
        {
            bool running = relay != null, editable = !running && !starting;
            lan.IsEnabled = autoProxy.IsEnabled = editable;
            port.IsReadOnly = ip.IsReadOnly = !editable;
            upstream.IsReadOnly = !editable || autoProxy.IsChecked == true;
            toggle.IsEnabled = refresh.IsEnabled = !starting;
            test.IsEnabled = running && !testing;
            Get<TextBlock>("TestText").Text = testing ? "正在测试…" : "测试连接";
            status.Text = running ? "共享中" : starting ? "检测中" : "未开启";
            status.Foreground = ColorOf(running ? "#08644F" : "#53667E");
            Get<Border>("StatusBox").Background = ColorOf(running ? "#D9F5EA" : "#E5EAF2");
            Get<System.Windows.Shapes.Ellipse>("Dot").Fill = ColorOf(running ? "#059970" : "#7A899B");
            Get<TextBlock>("ActionText").Text = running ? "停止共享" : starting ? "检查电脑代理…" : "开始共享";
            Get<TextBlock>("ActionIcon").Text = running ? "\uE71A" : "\uE768";
            toggle.Background = ColorOf(running ? "#203858" : "#225DE0");
            if (!running) client.Text = "未连接";
        }

        void Display(string message, bool bad)
        {
            if (stateInfo == message && stateBad == bad) return;
            stateInfo = message;
            stateBad = bad;
            info.Text = message;
            info.ToolTip = message;
            info.Foreground = ColorOf(bad ? "#AA4314" : "#435F80");
            Get<TextBlock>("InfoIcon").Text = bad ? "\uE7BA" : "\uE946";
            Get<TextBlock>("InfoIcon").Foreground = info.Foreground;
        }

        void Note(string message, bool bad, int seconds)
        {
            testNote = message;
            testBad = bad;
            noteUntil = (int)watch.Elapsed.TotalSeconds + seconds;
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
            if (invalidRules) { Display(ModeSummary(), true); return; }
            int p, proxyPort;
            string host;
            LanOption option = Selected;
            if (option == null) { Display("请先连接与设备相同的局域网，再点「重新检测」。", true); return; }
            if (!Int32.TryParse(port.Text, out p) || p < 1024 || p > 65535)
            { Display("共享端口请填 1024 到 65535 之间的数字。", true); return; }
            port.Text = p.ToString();
            if (autoProxy.IsChecked == true) SetProxy();
            if (!NetworkInfo.TryParseProxy(upstream.Text, out host, out proxyPort))
            { Display("请打开系统代理，或取消「读取系统代理」并填写 HTTP 地址，如 127.0.0.1:10808。", true); return; }
            if (p == proxyPort && host != "127.0.0.1")
            { Display("共享端口与代理端口可能冲突，请改用其他共享端口。", true); return; }
            string pin = ip.Text.Trim();
            IPAddress peer;
            if (pin != "" && (!IPAddress.TryParse(pin, out peer) || peer.ToString() != pin ||
                 IPAddress.IsLoopback(peer) || !option.IsLocalPeer(peer) || peer.Equals(option.Address)))
            { Display("请填写与电脑同网段的设备 IPv4 地址，或留空自动绑定。", true); return; }
            starting = true;
            UpdateControls();
            testNote = null;
            Display("正在连接 " + host + ":" + proxyPort + " …", false);
            try
            {
                if (!await CanConnect(host, proxyPort))
                { Display("电脑代理连接失败，请检查 Clash 是否已运行、端口是否正确。", true); return; }
                if (closing) return;
#if PREVIEW
                relay = new Relay(option, 0, host, proxyPort, pin, true, currentPolicy);
#else
                relay = new Relay(option, p, host, proxyPort, pin, false, currentPolicy);
#endif
                SaveSettings();
                previous = 0;
                lastTick = watch.ElapsedMilliseconds;
                total.Text = "0 MiB";
                ShowRelayInfo();
            }
            catch (SocketException ex)
            {
                Display(ex.SocketErrorCode == SocketError.AddressAlreadyInUse || ex.SocketErrorCode == SocketError.AccessDenied
                    ? "端口已被占用或保留。请换一个共享端口，如 18081，再开启共享。"
                    : "无法监听所选网卡，请重新检测或更换端口。", true);
            }
            catch (Exception ex) { Display("共享未启动。" + ex.Message, true); }
            finally { starting = false; UpdateControls(); }
        }

        void Stop(string message, bool bad)
        {
            if (relay != null) relay.Dispose();
            relay = null;
            speed.Text = "0 KiB/s";
            testNote = null;
            testing = false;
            UpdateControls();
            Display(message, bad);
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
                if (testNote != null && watch.Elapsed.TotalSeconds >= noteUntil)
                { testNote = null; Display("共享未开启。更新时请保持电脑和代理软件运行。", false); }
                return;
            }
            if (relay.Failed) { Stop("网络连接中断。请在联网后重新检测。", true); return; }
            if (addressChanged)
            {
                addressChanged = false;
                var current = Selected;
                if (current == null || !NetworkInfo.GetLanOptions().Exists(x =>
                    x.Address.Equals(current.Address) && x.Mask.Equals(current.Mask) && x.Name == current.Name))
                {
                    Stop("原网卡地址已失效，请点「重新检测」后再开启共享。", true);
                    return;
                }
            }
            long now = watch.ElapsedMilliseconds, n = relay.Bytes;
            speed.Text = Size(1000.0 * (n - previous) / Math.Max(1, now - lastTick), true);
            total.Text = Size(n, false);
            previous = n;
            lastTick = now;
            ShowRelayInfo();
        }

        void ShowRelayInfo()
        {
            client.Text = String.IsNullOrEmpty(relay.Peer) ? "等待连接" : relay.Peer;
            client.FontSize = String.IsNullOrEmpty(relay.Peer) ? 17 : 20;
            if (testNote != null && watch.Elapsed.TotalSeconds < noteUntil) { Display(testNote, testBad); return; }
            if (!String.IsNullOrEmpty(relay.Notice)) Display(relay.Notice, true);
            else if (relay.Active > 0)
                Display("正在转发 " + relay.Active + " 路连接，最近访问 " + relay.LastHost, false);
            else if (relay.Bytes > 0)
                Display("暂无传输。切换设备时，可停止共享后重新开启。", false);
            else Display(ModeSummary(), false);
        }

        // Verify real TLS through the local listener, without using a system proxy twice.
        static async Task<bool> CheckHost(string proxy, string name)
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
                        var bytes = Encoding.ASCII.GetBytes("CONNECT " + dest + ":443 HTTP/1.1\r\nHost: " + dest + ":443\r\n\r\n");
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
            Note("正在通过共享代理验证 HTTPS 连接…", false, 14);
            string[] sites = original.Mode == AccessMode.All
                ? new[] { "www.google.com", "github.com" }
                : original.RulesText.Split(new[]{'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            string first = sites[0];
            Task<bool> a = CheckHost(endpoint, first);
            Task<bool> b = sites.Length >= 2 ? CheckHost(endpoint, sites[1]) : Task.FromResult(true);
            await Task.WhenAll(a, b);
            if (closing || relay != current) return;
            if (original == currentPolicy)
            {
                string result = first + (a.Result ? " 通过" : " 未通过");
                if (sites.Length >= 2) result += "    ·    " + sites[1] + (b.Result ? " 通过" : " 未通过");
                Note("本机 HTTPS 测试    " + result, !(a.Result && b.Result), 20);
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
                    MessageBox.Show("程序已在运行，请从任务栏打开原窗口。", "LanRelay 局域网代理共享");
                    return;
                }
                try
                {
                    var app = new Application();
                    var ui = new AppUI();
                    app.Run(ui.w);
                }
                catch (Exception ex) { MessageBox.Show("启动失败。" + ex.GetBaseException().Message, "LanRelay 局域网代理共享"); }
                finally { singleton.ReleaseMutex(); }
            }
        }
#if PREVIEW
        static void Preview(string[] args)
        {
            var app = new Application();
            var ui = new AppUI();
            ui.w.Loaded += async delegate
            {
                try
                {
                    for (int i=0; i<60 && ui.starting; i++) await Task.Delay(100);
                    if (ui.relay == null) throw new Exception(ui.info.Text);
                    await Task.Delay(300);
                    var sample = new LanOption { Name = "Wi-Fi", Address = IPAddress.Parse("192.168.1.100"),
                        Mask = IPAddress.Parse("255.255.255.0") };
                    ui.lan.ItemsSource = new[]{sample};
                    ui.lan.SelectedItem = sample;
                    ui.upstream.Text = "127.0.0.1:7890";
                    await Task.Delay(120);
                    Capture(ui.w, args[0]);
                    ui.RunTests();
                    for (int i=0; i<160 && ui.testing; i++) await Task.Delay(100);
                    Console.WriteLine(ui.info.Text);
                    if (ui.testBad || ui.testing) Environment.ExitCode = 2;
                    var dialog = ui.RulesWindow();
                    dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                    dialog.ShowInTaskbar = false; dialog.ShowActivated = false; dialog.Left = -5000;
                    dialog.Show();
                    ((Button)dialog.FindName("Google")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(120);
                    if (args.Length > 3) Capture(dialog, args[3]);
                    ((Button)dialog.FindName("Apply")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (ui.currentPolicy.Mode != AccessMode.Custom || !ui.currentPolicy.Allows("www.google.com",443,true)
                        || ui.currentPolicy.Allows("apple.com",443,true)) throw new Exception("Custom mode failed");
                    ui.Get<Button>("AllowAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (ui.currentPolicy.Mode != AccessMode.All) throw new Exception("All mode failed");
                    ui.Get<Button>("Custom").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (ui.currentPolicy.Mode != AccessMode.Custom) throw new Exception("Custom mode recall failed");
                    Console.WriteLine("GUI shortcut and rule editing tests passed");
                    ui.Get<Button>("AllowAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ui.Stop("共享已停止。可以调整网卡、端口和代理设置。", false);
                    await Task.Delay(150);
                    Capture(ui.w, args[1]);
                    ui.savedLan = ""; ui.lan.SelectedItem = null; ui.Reload();
                    ui.Start();
                    for (int i=0; i<60 && ui.starting; i++) await Task.Delay(100);
                    if (ui.relay == null) throw new Exception("Restart failed: "+ui.info.Text);
                    ui.Stop("已停止", false);
                    ui.port.Text = "65536";
                    ui.Start();
                    if (!ui.stateBad || ui.relay != null) throw new Exception("Invalid port accepted");
                    ui.port.Text = "18080";
                    ui.ip.Text = "192.0.2.123";
                    ui.Start();
                    if (!ui.stateBad || ui.relay != null) throw new Exception("Off-LAN peer accepted");
                    ui.ip.Clear();
                    Console.WriteLine("Restart, invalid port and off-subnet IP tests passed");
                    var help = Load("Help.xaml");
                    GetHelpText(help, "192.168.1.100:18080");
                    help.WindowStartupLocation=WindowStartupLocation.Manual;
                    help.ShowInTaskbar = false; help.ShowActivated = false; help.Left = -5000;
                    help.Show();
                    await Task.Delay(150);
                    Capture(help, args[2]);
                    help.Close();
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
                finally { ui.w.Close(); }
            };
            ui.w.ShowInTaskbar=false; ui.w.ShowActivated=false;
            ui.w.WindowStartupLocation=WindowStartupLocation.Manual; ui.w.Left = -5000;
            app.Run(ui.w);
        }
        static void Capture(Window window, string name)
        {
            var content = (FrameworkElement)window.Content;
            content.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var f = File.Create(name)) encoder.Save(f);
        }
#endif
    }
}
