using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LanRelay
{
    sealed partial class AppUI
    {
        AccessPolicy currentPolicy = AccessPolicy.Create(AccessMode.All, "");
        string customRules = "";
        bool invalidRules;
        string PolicyFile { get { return Path.Combine(Path.GetDirectoryName(settings), "rules.txt"); } }

        void SetupModes()
        {
#if !PREVIEW
            try
            {
                if (File.Exists(PolicyFile))
                {
                    string raw = File.ReadAllText(PolicyFile);
                    int p = raw.IndexOf('\n');
                    string mode = p >= 0 ? raw.Substring(0, p).TrimEnd('\r') : "";
                    if (mode != "All" && mode != "Custom") throw new InvalidDataException();
                    currentPolicy = AccessPolicy.Create(mode == "Custom" ? AccessMode.Custom : AccessMode.All, raw.Substring(p+1));
                    customRules = currentPolicy.RulesText;
                }
            }
            catch { invalidRules = true; }
#endif
            Get<Button>("AllowAll").Click += delegate { SwitchPolicy(AccessPolicy.Create(AccessMode.All, customRules)); };
            Get<Button>("Custom").Click += delegate
            {
                if (currentPolicy.Mode == AccessMode.Custom || String.IsNullOrEmpty(customRules)) EditRules();
                else SwitchPolicy(AccessPolicy.Create(AccessMode.Custom, customRules));
            };
            Get<Button>("EditRules").Click += delegate { EditRules(); };
            DrawModes();
        }

        void DrawModes()
        {
            bool all = currentPolicy.Mode == AccessMode.All;
            SetSelected("AllowAll", "AllMark", all && !invalidRules);
            SetSelected("Custom", "CustomMark", !all && !invalidRules);
            Get<TextBlock>("CustomLabel").Text = currentPolicy.Count == 0 ? "指定放行" : "指定放行  ·  " + currentPolicy.Count;
        }

        void SetSelected(string button, string mark, bool on)
        {
            Button b = Get<Button>(button);
            b.Background = ColorOf(on ? "#E5EFFF" : "#FFFFFF");
            b.BorderBrush = ColorOf(on ? "#3774EE" : "#D6DFEB");
            b.Foreground = ColorOf(on ? "#134FBF" : "#415F81");
            Get<TextBlock>(mark).Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }

        string ModeSummary()
        {
            if (invalidRules) return "规则文件读取失败。已暂停共享，请重新选择放行范围。";
            return currentPolicy.Mode == AccessMode.All
                ? "仅限一台设备，网页请求交给电脑代理决定直连、代理或拒绝。"
                : "仅允许列表中的 " + currentPolicy.Count + " 项及其子域名。点右侧铅笔编辑列表。";
        }

        void SwitchPolicy(AccessPolicy next)
        {
            currentPolicy = next;
            customRules = next.RulesText;
            invalidRules = false;
            if (relay != null) relay.SetPolicy(next);
            DrawModes();
            testNote = null;
            Display(ModeSummary(), false);
#if !PREVIEW
            try
            {
                string dir = Path.GetDirectoryName(PolicyFile);
                Directory.CreateDirectory(dir);
                string tmp = Path.Combine(dir, "rules-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(tmp, next.Mode.ToString() + Environment.NewLine + customRules);
                if (File.Exists(PolicyFile)) File.Replace(tmp, PolicyFile, null);
                else File.Move(tmp, PolicyFile);
            }
            catch { Note("当前规则已生效，但未能保存。下次打开时请检查放行范围。", true, 12); }
#endif
        }

        const string Google = "google.com\ngstatic.com\ngoogleapis.com\ngoogleusercontent.com\nggpht.com";

        Window RulesWindow()
        {
            var dlg = Load("Rules.xaml");
            dlg.Owner = w;
            dlg.MaxHeight = SystemParameters.WorkArea.Height - 8;
            TextBox input = (TextBox)dlg.FindName("Entries");
            TextBlock hint = (TextBlock)dlg.FindName("Hint");
            TextBlock warning = (TextBlock)dlg.FindName("Warning");
            Button last = (Button)dlg.FindName("Last");
            string host = relay == null ? null : relay.BlockedHost;
            last.IsEnabled = !String.IsNullOrEmpty(host);
            last.ToolTip = last.IsEnabled ? host : "暂时没有被拦截的域名";
            string initial = warning.Text;
            input.TextChanged += delegate
            {
                hint.Visibility = String.IsNullOrWhiteSpace(input.Text) ? Visibility.Visible : Visibility.Collapsed;
                warning.Foreground = ColorOf("#526787");
                warning.Text = initial;
            };
            input.Text = customRules;
            Action<string> add = delegate(string value)
            {
                try
                {
                    input.Text = AccessPolicy.Create(AccessMode.Custom, input.Text + "\n" + value).RulesText;
                    input.CaretIndex = input.Text.Length;
                    input.ScrollToEnd();
                }
                catch (ArgumentException ex) { warning.Text = ex.Message; warning.Foreground = ColorOf("#AA4314"); }
            };
            last.Click += delegate { add(host); };
            ((Button)dlg.FindName("Google")).Click += delegate { add(Google); };
            ((Button)dlg.FindName("Clear")).Click += delegate { input.Clear(); input.Focus(); };
            ((Button)dlg.FindName("Apply")).Click += delegate
            {
                try
                {
                    SwitchPolicy(AccessPolicy.Create(AccessMode.Custom, input.Text));
                    dlg.Close();
                }
                catch (ArgumentException ex)
                {
                    warning.Text = ex.Message;
                    warning.Foreground = ColorOf("#AA4314");
                    input.Focus();
                }
            };
            return dlg;
        }

        void EditRules() { RulesWindow().ShowDialog(); }
    }
}
