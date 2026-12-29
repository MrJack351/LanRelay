using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace LanRelay
{
    sealed partial class AppUI
    {
        const string Google = "google.com\ngstatic.com\ngoogleapis.com\ngoogleusercontent.com\nggpht.com";

        void SetupModes()
        {
            Get<Button>("AllowAll").Click += delegate
            { SwitchPolicy(AccessPolicy.Create(AccessMode.All,currentPolicy.RulesText)); };
            Get<Button>("Custom").Click += delegate
            {
                if (currentPolicy.Mode == AccessMode.Custom || currentPolicy.Count == 0) RulesWindow().ShowDialog();
                else SwitchPolicy(AccessPolicy.Create(AccessMode.Custom,currentPolicy.RulesText));
            };
            Get<Button>("EditRules").Click += delegate { RulesWindow().ShowDialog(); };
        }

        void DrawModes()
        {
            bool all = currentPolicy.Mode == AccessMode.All;
            Mark("AllowAll",all,T("全部放行","Allow all"));
            Mark("Custom",!all,T("指定放行","Allow list") + (currentPolicy.Count > 0 ? "  ·  " + currentPolicy.Count : ""));
            Get<TextBlock>("PolicyInfo").Text = all ?
                T("由上游代理决定直连、代理或拒绝。设备单独设置的规则优先。","The upstream proxy handles routing. Individual device rules take priority.") :
                T("仅放行列表中的域名、子域和 IP。设备单独设置的规则优先。","Allow listed domains, subdomains and IPs. Device rules take priority.");
        }

        void Mark(string id,bool on,string text)
        {
            var b = Get<Button>(id);
            b.Background = ColorOf(on ? "#E6EFFF" : "#FFFFFF");
            b.BorderBrush = ColorOf(on ? "#3774EE" : "#D6DFEB");
            b.Foreground = ColorOf(on ? "#134FBF" : "#415F81");
            b.Content = (on ? "✓  " : "") + text;
        }

        void SwitchPolicy(AccessPolicy next)
        {
            currentPolicy = next;
            if (relay != null) relay.SetPolicy(next);
            DrawModes();
            if (SaveSettings()) Note(T("默认规则已应用。","Default rules updated."),false,5);
        }

        Window RulesWindow(string device = null)
        {
            var dlg = Load("Rules.xaml");
            dlg.Owner = w;
            dlg.MaxHeight = SystemParameters.WorkArea.Height - 8;
            var input = (TextBox)dlg.FindName("Entries");
            var hint = (TextBlock)dlg.FindName("Hint");
            var warning = (TextBlock)dlg.FindName("Warning");
            var last = (Button)dlg.FindName("Last");
            var google = (Button)dlg.FindName("Google");
            var inherit = (RadioButton)dlg.FindName("Default");
            var all = (RadioButton)dlg.FindName("All");
            var list = (RadioButton)dlg.FindName("List");
            var deny = (CheckBox)dlg.FindName("Deny");
            deny.IsChecked = device != null && blocked.Contains(device);
            var clear = (Button)dlg.FindName("Clear");
            AccessPolicy choice = currentPolicy;
            if (device != null) devicePolicies.TryGetValue(device,out choice);
            string host = relay == null ? null : relay.Events().Reverse()
                .Where(e => e.Result == "blocked" && !String.IsNullOrEmpty(e.Host) && (device == null || e.IP == device))
                .Select(e=>e.Host).FirstOrDefault();
            ((TextBlock)dlg.FindName("Heading")).Text = device == null ? T("指定放行","Default allow list") :
                T("设备规则  ·  ","Device rules  ·  ") + device;
            ((StackPanel)dlg.FindName("Choices")).Visibility = device == null ? Visibility.Collapsed : Visibility.Visible;
            last.ToolTip = host ?? T("暂无被拦截的域名","No recent blocks");
            string initial = warning.Text;
            Action update = delegate
            {
                bool edit = list.IsChecked == true;
                input.IsEnabled = google.IsEnabled = clear.IsEnabled = edit;
                last.IsEnabled = edit && !String.IsNullOrEmpty(host);
                hint.Visibility = String.IsNullOrWhiteSpace(input.Text) ? Visibility.Visible : Visibility.Collapsed;
                warning.Foreground = ColorOf("#526787");
                warning.Text = edit ? initial : inherit.IsChecked == true ?
                    T("移除此设备的独立规则，跟随默认放行范围。","Remove this override and follow the default access policy.") :
                    T("这台设备可访问上游允许的所有目标，不受默认列表限制。","This device can reach all upstream destinations, even outside the default list.");
                if (deny.IsChecked == true)
                    warning.Text = T("禁用优先于放行规则，恢复接入后再使用所选规则。","Blocking takes priority. The selected rule applies after you unblock this device.");
            };
            input.TextChanged += delegate { update(); };
            all.Checked += delegate { update(); };
            list.Checked += delegate { update(); };
            inherit.Checked += delegate { update(); };
            deny.Click += delegate { update(); };
            if (device == null || (choice != null && choice.Mode == AccessMode.Custom)) list.IsChecked = true;
            else if (choice == null) inherit.IsChecked = true;
            else all.IsChecked = true;
            input.Text = choice == null ? "" : choice.RulesText;
            update();
            Action<Exception> error = delegate(Exception ex)
            {
                warning.Text = T(ex.Message,"Enter one valid domain, IP address or HTTP(S) URL per line. A list cannot be empty.");
                warning.Foreground = ColorOf("#AA4314");
                input.Focus();
            };
            Action<string> add = delegate(string value)
            {
                try
                {
                    input.Text = AccessPolicy.Create(AccessMode.Custom,input.Text + "\n" + value).RulesText;
                    input.CaretIndex = input.Text.Length;
                    input.ScrollToEnd();
                }
                catch (ArgumentException ex) { error(ex); }
            };
            last.Click += delegate { add(host); };
            google.Click += delegate { add(Google); };
            clear.Click += delegate { input.Clear(); input.Focus(); };
            ((Button)dlg.FindName("Apply")).Click += delegate
            {
                try
                {
                    var policy = inherit.IsChecked == true ? null : all.IsChecked == true ?
                        AccessPolicy.Create(AccessMode.All,"") : AccessPolicy.Create(AccessMode.Custom,input.Text);
                    if (device == null) SwitchPolicy(policy);
                    else ApplyDevice(device,deny.IsChecked == true,policy);
                    dlg.Close();
                }
                catch (ArgumentException ex) { error(ex); }
            };
            return dlg;
        }
    }
}
