using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Forms = System.Windows.Forms;

namespace LanRelay
{
    sealed partial class AppUI
    {
        readonly List<Action> labels = new List<Action>();
        Forms.NotifyIcon tray;
        Forms.ToolStripMenuItem showItem, toggleItem, exitItem;
        bool checking;
        string T(string zh,string en) { return english ? en : zh; }

        // Each static label is stored beside its translation in the XAML.
        void Translate(object value, Action<string> set, bool keep)
        {
            string text = value as string;
            if (text == null) return;
            var parts = text.Split('|');
            if (parts.Length != 2) return;
            Action change = delegate { set(T(parts[0],parts[1])); };
            if (keep) labels.Add(change);
            change();
        }

        void TranslateTree(DependencyObject node, bool keep)
        {
            var element = node as FrameworkElement;
            if (element != null) Translate(element.ToolTip,s => element.ToolTip = s,keep);
            var win = node as Window;
            if (win != null) Translate(win.Title,s => win.Title = s,keep);
            var text = node as TextBlock;
            if (text != null) { Translate(text.Text,s => text.Text = s,keep); return; }
            var control = node as ContentControl;
            if (control != null) Translate(control.Content,s => control.Content = s,keep);
            var view = node as ListView;
            if (view != null && view.View is GridView)
                foreach (var column in ((GridView)view.View).Columns)
                    Translate(column.Header,s => column.Header = s,keep);
            foreach (object item in LogicalTreeHelper.GetChildren(node))
                if (item is DependencyObject) TranslateTree((DependencyObject)item, keep);
        }

        Window Load(string file)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(file))
            {
                var window = (Window)XamlReader.Load(s);
                TranslateTree(window,file == "Main.xaml");
                return window;
            }
        }

        void SetLanguage()
        {
            foreach (var change in labels) change();
            Get<Button>("Language").Content = T("English","简体中文");
            UpdateAddress();
            UpdateControls();
            DrawModes();
            Navigate(activePage);
            noteUntil = 0;
            ShowRelayInfo();
        }

        void SetupDesktop()
        {
            Get<Button>("Language").Click += delegate { english = !english; SetLanguage(); SaveSettings(); };
            Get<Button>("Help").Click += delegate { HelpWindow().ShowDialog(); };
            Get<Button>("ShowQR").Click += delegate { ShowCode(); };
            Get<Button>("Check").Click += delegate { CheckVersion(true); };
            try
            {
                var menu = new Forms.ContextMenuStrip();
                showItem = new Forms.ToolStripMenuItem();
                showItem.Click += delegate { RestoreWindow(); };
                toggleItem = new Forms.ToolStripMenuItem();
                toggleItem.Click += delegate
                {
                    RestoreWindow();
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                exitItem = new Forms.ToolStripMenuItem();
                exitItem.Click += delegate { RestoreWindow(); w.Close(); };
                menu.Items.Add(showItem);
                menu.Items.Add(toggleItem);
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add(exitItem);
                tray = new Forms.NotifyIcon {
                    Text = "LanRelay", ContextMenuStrip = menu,
                    Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),
                    Visible = false
                };
                tray.DoubleClick += delegate { RestoreWindow(); };
#if !PREVIEW
                tray.Visible = true;
#endif
                w.StateChanged += delegate { if (w.WindowState == WindowState.Minimized && tray != null) w.Hide(); };
            }
            catch { CloseTray(); }
        }

        void RefreshTray()
        {
            if (tray == null) return;
            showItem.Text = T("打开 LanRelay","Open LanRelay");
            exitItem.Text = T("退出","Exit");
            toggleItem.Text = toggle.Content.ToString();
            toggleItem.Enabled = toggle.IsEnabled;
            tray.Text = "LanRelay · " + status.Text + (relay == null ? "" : " · " + Endpoint);
        }

        void RestoreWindow()
        {
            if (closing) return;
            w.Show();
            w.WindowState = WindowState.Normal;
            w.Activate();
        }

        void CloseTray()
        {
            if (tray == null) return;
            tray.Visible = false;
            if (tray.ContextMenuStrip != null) tray.ContextMenuStrip.Dispose();
            if (tray.Icon != null) tray.Icon.Dispose();
            tray.Dispose();
            tray = null;
        }

        void ShowCode()
        {
            var stack = new StackPanel { Margin = new Thickness(20) };
            var qr = new Image { Source = Get<Image>("QRCode").Source, Width = 330, Height = 330 };
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(qr,System.Windows.Media.BitmapScalingMode.NearestNeighbor);
            stack.Children.Add(qr);
            stack.Children.Add(new TextBlock { Text = Extras.QrText(Endpoint), TextAlignment = TextAlignment.Center,
                FontSize = 17, FontFamily = new System.Windows.Media.FontFamily("Consolas") });
            stack.Children.Add(new TextBlock { Text = T("扫码查看参数，需在设备上手动填写。",
                "Scan for details. Enter settings manually."), TextAlignment = TextAlignment.Center, Margin = new Thickness(0,14,0,6) });
            var dialog = new Window { Owner = w, Content = stack, Title = "LanRelay · QR", SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            dialog.ShowDialog();
        }

        Window HelpWindow()
        {
            var dlg = Load("Help.xaml");
            dlg.Owner = w;
            dlg.MaxHeight = SystemParameters.WorkArea.Height - 12;
            ((TextBlock)dlg.FindName("ActualAddress")).Text = Endpoint;
            ((Button)dlg.FindName("CloseHelp")).Click += delegate { dlg.Close(); };
            return dlg;
        }

        async void CheckVersion(bool interactive)
        {
            string today = DateTime.UtcNow.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if (checking || (!interactive && lastCheck == today)) return;
            checking = true;
            Get<Button>("Check").IsEnabled = false;
            if (interactive) Note(T("正在检查 GitHub…","Checking GitHub…"),false,14);
            lastCheck = today;
            SaveSettings();
            try
            {
                string tag = await Extras.CheckUpdateAsync();
                if (closing || (!interactive && autoCheck.IsChecked != true)) return;
                if (tag.Length == 0)
                {
                    if (interactive) Note(T("已是最新正式版。","You have the latest stable release."),false,8);
                    return;
                }
                if (MessageBox.Show(w, T("发现新版 ", "New version available: ") + tag +
                    T("。要在浏览器中查看发布说明吗？"," Open the release page in your browser?"),
                    "LanRelay",MessageBoxButton.YesNo,MessageBoxImage.Information) == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo("https://github.com/MrJack351/LanRelay/releases/tag/" + tag) { UseShellExecute = true });
            }
            catch
            {
                if (interactive && !closing) Note(T("无法检查更新，请确认能访问 GitHub。","Update check failed. Check connectivity to GitHub."),true,10);
            }
            finally { checking = false; Get<Button>("Check").IsEnabled = true; }
        }
    }
}
