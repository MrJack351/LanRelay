#if PREVIEW
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LanRelay
{
    sealed partial class AppUI
    {
        static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

        static void Offscreen(Window target)
        {
            target.WindowStartupLocation = WindowStartupLocation.Manual;
            target.Left = -5000;
            target.ShowInTaskbar = false;
            target.ShowActivated = false;
        }

        static void Verify(bool match, string message)
        {
            if (!match) throw new Exception(message);
        }

        static void PreferencesTest(string dir)
        {
            string path = Path.Combine(dir,"preferences-v2.json");
            string rules = Path.Combine(dir,"rules.txt");
            File.WriteAllLines(Path.Combine(dir,"options.txt"),new[]{"18182","manual","127.0.0.1:18000","192.168.1.12","no","Wi-Fi"});
            File.WriteAllText(rules,"Custom\r\nexample.org");
            var p = Preferences.Read(path);
            Verify(!p.Multi && !p.Auth && p.Mode=="Custom" && !p.AutoStart && p.Port=="18182" &&
                p.Pin=="192.168.1.12" && p.Rules=="example.org","Failed to migrate v1.1.0");
            p.ProtectedPassword=Preferences.Protect("test-only-not-in-file");
            p.Auth=true;
            p.Save(path);
            Verify(!File.ReadAllText(path).Contains("test-only-not-in-file") &&
                Preferences.Read(path).Password()=="test-only-not-in-file","Password storage");
            File.Delete(path);
            File.WriteAllText(rules,"Invalid");
            bool refused = false;
            try { Preferences.Read(path); } catch (InvalidDataException) { refused = true; }
            Verify(refused,"Damaged policy accepted");
            File.Delete(rules);
            File.Delete(Path.Combine(dir,"options.txt"));
            Console.WriteLine("PASS: v1.1 migration, malformed settings and Windows password protection");
        }

        static void Preview(string[] args)
        {
            var app = new Application();
            string dir = Path.Combine(Path.GetTempPath(),"LanRelay-test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            PreferencesTest(dir);
            settings = Path.Combine(dir,"preferences-v2.json");
            var ui = new AppUI();
            ui.w.Loaded += async delegate
            {
                try
                {
                    for (int i=0; i<160 && ui.starting; ++i) await Task.Delay(100);
                    Verify(ui.relay != null && ui.core.Running,ui.info.Text);
                    Verify(ui.tray != null && ui.tray.ContextMenuStrip.Items.Count==4,"Tray initialization");
                    ui.w.WindowState=WindowState.Minimized;
                    await Task.Delay(90);
                    Verify(!ui.w.IsVisible && ui.relay!=null,"Tray minimize");
                    ui.w.Show(); ui.w.WindowState=WindowState.Normal;
                    ui.RunTests();
                    for (int i=0;i<160 && ui.testing;++i) await Task.Delay(100);
                    Console.WriteLine(ui.info.Text);
                    Verify(!ui.testing && !ui.stateBad, "TLS checks");
                    ui.tick.Stop();
                    ui.relay.ClearEvents();
                    var sample = new LanOption { Name="Wi-Fi",Address=IPAddress.Parse("192.168.1.100"),Mask=IPAddress.Parse("255.255.255.0") };
                    ui.lan.ItemsSource = new[]{sample}; ui.lan.SelectedItem=sample;
                    ui.upstream.Text="127.0.0.1:7890";
                    ui.multi.IsChecked=true; ui.UpdateControls();
                    ui.Get<TextBlock>("Client").Text="2";
                    ui.Get<TextBlock>("Up").Text="124 KiB/s";
                    ui.Get<TextBlock>("Down").Text="6.52 MiB/s";
                    ui.Get<TextBlock>("Total").Text="84.8 MiB";
                    ui.Display("活动连接  5    ·    github.com",false);
                    Verify(ui.Get<Image>("QRCode").Source != null,"QR missing");
                    await Task.Delay(120);
                    Capture(ui.w,args[0]);
                    var dialog = ui.RulesWindow();
                    Offscreen(dialog); dialog.Show();
                    Click((Button)dialog.FindName("Google"));
                    await Task.Delay(100);
                    if(args.Length>3) Capture(dialog,args[3]);
                    Click((Button)dialog.FindName("Apply"));
                    Verify(ui.currentPolicy.Mode==AccessMode.Custom && ui.currentPolicy.Count==5,"Allow list");
                    Click(ui.Get<Button>("AllowAll"));
                    Verify(ui.currentPolicy.Mode==AccessMode.All,"Allow all");
                    Click(ui.Get<Button>("Custom"));
                    Verify(ui.currentPolicy.Mode==AccessMode.Custom,"Rules recall");
                    Click(ui.Get<Button>("AllowAll"));
                    Click(ui.Get<Button>("NavDevices"));
                    dialog = ui.RulesWindow("192.168.1.52");
                    Offscreen(dialog); dialog.Show();
                    ((RadioButton)dialog.FindName("List")).IsChecked=true;
                    Click((Button)dialog.FindName("Google"));
                    Click((Button)dialog.FindName("Apply"));
                    Verify(ui.devicePolicies["192.168.1.52"].Count==5,"Device policy");
                    Click(ui.Get<Button>("Block"));
                    Verify(ui.blocked.Contains("192.168.1.52"),"Block button");
                    Click(ui.Get<Button>("Block"));
                    Verify(!ui.blocked.Contains("192.168.1.52"),"Unblock button");
                    ui.ApplyDevice("192.168.1.78",true,null);
                    ui.DrawDevices(new[] {
                      new DeviceInfo{ IP="192.168.1.36",Active=4,Downloaded=83000000,Uploaded=1755260,LastSeen=DateTime.Today.AddHours(13).AddMinutes(42) },
                      new DeviceInfo{ IP="192.168.1.52",Active=1,Downloaded=4210012,Uploaded=156710,LastSeen=DateTime.Today.AddHours(13).AddMinutes(41) }
                    });
                    ui.peers.SelectedIndex=1;
                    ui.Display("活动连接  5    ·    github.com",false);
                    await Task.Delay(100);
                    if(args.Length>4) Capture(ui.w,args[4]);
                    Click(ui.Get<Button>("Language"));
                    Verify(ui.english && ui.toggle.Content.ToString()=="Stop sharing","English controls");
                    Click(ui.Get<Button>("NavLogs"));
                    ui.DrawEvents(new[] {
                        new RelayEvent{ IP="192.168.1.36",Host="github.com",Time=DateTime.Today.AddHours(11),Protocol="HTTPS",Port=443,Result="allowed"},
                        new RelayEvent{ IP="192.168.1.52",Host="example.org",Time=DateTime.Today.AddHours(12),Protocol="SOCKS5",Port=443,Result="blocked"}
                    });
                    await Task.Delay(100);
                    if(args.Length>5) Capture(ui.w,args[5]);
                    Click(ui.Get<Button>("NavOverview"));
                    ui.Display("Active connections  5    ·    github.com",false);
                    await Task.Delay(100);
                    if(args.Length>6) Capture(ui.w,args[6]);
                    ui.Stop("Sharing stopped.",false);
                    Click(ui.Get<Button>("NavSettings"));
                    await Task.Delay(100);
                    Capture(ui.w,args[1]);
                    var help=ui.HelpWindow();
                    Offscreen(help); help.Show();
                    await Task.Delay(100);
                    Capture(help,args[2]);
                    help.Close();
                    var saved=Preferences.Read(settings);
                    Verify(saved.English && saved.Multi && saved.Overrides.Count == 1 && saved.Blocked.Single()=="192.168.1.78","Persist device policies");
                    Console.WriteLine("PASS: tray, languages, QR, device controls and saved rules");
                    ui.lan.SelectedItem=null; ui.savedLan=""; ui.Reload();
                    ui.port.Text="65536"; ui.Start(); Verify(ui.stateBad && ui.relay==null,"Port bounds");
                    ui.port.Text="18080"; ui.multi.IsChecked=false;
                    ui.ip.Text="192.0.2.123"; ui.Start(); Verify(ui.stateBad && ui.relay==null,"Off-subnet pin");
                    ui.ip.Clear(); ui.auth.IsChecked=true;
                    ui.Start(); Verify(ui.stateBad && ui.relay==null,"Empty credentials");
                    ui.user.Text="preview"; ui.password.Password="preview-demo-only";
                    ui.Start();
                    for (int i=0; i<160 && ui.starting; ++i) await Task.Delay(100);
                    Verify(ui.relay!=null && ui.core.Running,"Authenticated restart");
                    ui.RunTests();
                    for (int i=0; i<160 && ui.testing; ++i) await Task.Delay(100);
                    Console.WriteLine(ui.info.Text);
                    Verify(!ui.testing && !ui.stateBad,"Authenticated HTTPS");
                    ui.core.Dispose(); ui.Tick();
                    Verify(ui.relay == null && ui.stateBad,"GOST loss did not stop listener");
                    Console.WriteLine("PASS: validation, restart, authenticated TLS, fail closed on engine exit");
                }
                catch(Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode=1; }
                finally { ui.ShutdownNetwork(); ui.w.Close(); }
            };
            Offscreen(ui.w);
            app.Run(ui.w);
            if (File.Exists(settings)) File.Delete(settings);
            Directory.Delete(dir,false);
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
    }
}
#endif
