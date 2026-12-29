using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LanRelay
{
    sealed partial class AppUI
    {
        sealed class Row
        {
            public string IP { get; set; }
            public string State { get; set; }
            public string Policy { get; set; }
            public string Down { get; set; }
            public string Up { get; set; }
            public string Seen { get; set; }
            public string Time { get; set; }
            public string Protocol { get; set; }
            public string Target { get; set; }
            public string Status { get; set; }
            public Brush Highlight { get; set; }
            public Brush Ink { get { return ColorOf("#263E5D"); } }
            public bool Same(Row other)
            {
                return IP == other.IP && State == other.State && Policy == other.Policy && Down == other.Down &&
                    Up == other.Up && Seen == other.Seen && Time == other.Time && Protocol == other.Protocol &&
                    Target == other.Target && Status == other.Status;
            }
        }

        ListView peers, history;
        Row Focused { get { return peers.SelectedItem as Row; } }

        bool ValidPeer(string value)
        {
            IPAddress addr;
            return Selected != null && IPAddress.TryParse(value,out addr) && value == addr.ToString()
                && !IPAddress.IsLoopback(addr) && Selected.IsLocalPeer(addr) && !Selected.Address.Equals(addr);
        }

        void SetupDevices()
        {
            peers = Get<ListView>("Peers");
            history = Get<ListView>("Events");
            peers.SelectionChanged += delegate { Selection(); };
            peers.MouseDoubleClick += delegate { if (Focused != null) RulesWindow(Focused.IP).ShowDialog(); };
            Get<Button>("Block").Click += delegate
            {
                var row = Focused;
                if (row == null) return;
                AccessPolicy saved;
                devicePolicies.TryGetValue(row.IP,out saved);
                ApplyDevice(row.IP,!blocked.Contains(row.IP),saved);
            };
            Get<Button>("DeviceEdit").Click += delegate { if (Focused != null) RulesWindow(Focused.IP).ShowDialog(); };
            Get<Button>("AddIP").Click += delegate
            {
                string value = Get<TextBox>("ManualIP").Text.Trim();
                if (!ValidPeer(value))
                {
                    Note(T("请填写所选网卡同一子网内的设备 IPv4 地址。","Enter a device IPv4 address on this subnet."),true,8);
                    return;
                }
                RulesWindow(value).ShowDialog();
            };
            Get<Button>("ClearLogs").Click += delegate
            {
                if (relay != null) relay.ClearEvents();
                RefreshLists(true);
            };
            Selection();
        }

        void ApplyDevice(string key,bool disable,AccessPolicy policy)
        {
            if (disable) blocked.Add(key); else blocked.Remove(key);
            if (policy == null) devicePolicies.Remove(key); else devicePolicies[key] = policy;
            if (relay != null) relay.SetDevice(key,disable,policy);
            RefreshLists(true);
            peers.SelectedItem = peers.Items.Cast<Row>().FirstOrDefault(x => x.IP == key);
            if (SaveSettings()) Note(key + (disable ? T(" 已禁用。"," blocked.") : T(" 规则已应用。"," rules updated.")),false,5);
        }

        void Selection()
        {
            var button = Get<Button>("Block");
            button.IsEnabled = Get<Button>("DeviceEdit").IsEnabled = Focused != null;
            bool disabled = Focused != null && blocked.Contains(Focused.IP);
            button.Content = disabled ? T("恢复接入","Unblock") : T("禁用设备","Block device");
            button.Foreground = ColorOf(disabled ? "#097757" : "#AA4215");
        }

        void RefreshLists(bool force)
        {
            if (peers == null) return;
            if (force || activePage == "Devices")
                DrawDevices(relay == null ? new DeviceInfo[0] : relay.Devices());
            if (force || activePage == "Logs")
                DrawEvents(relay == null ? new RelayEvent[0] : relay.Events());
        }

        void DrawDevices(DeviceInfo[] data)
        {
            var map = data.ToDictionary(x=>x.IP);
            var keys = map.Keys.Union(devicePolicies.Keys).Union(blocked).OrderBy(k=>k);
            var rows = new List<Row>();
            foreach (var key in keys)
            {
                DeviceInfo d; AccessPolicy policy;
                map.TryGetValue(key, out d);
                devicePolicies.TryGetValue(key,out policy);
                bool live = d != null && d.Active > 0;
                bool off = blocked.Contains(key);
                rows.Add(new Row {
                    IP = key,
                    State = off ? T("已禁用","Blocked") : live ? T("活动 ","Active ") + d.Active :
                        d == null ? T("未连接","Offline") : T("空闲","Idle"),
                    Highlight = ColorOf(off ? "#AF451F" : live ? "#04775B" : "#688098"),
                    Policy = policy == null ? T("继承默认","Default") : policy.Mode == AccessMode.All ?
                        T("全部放行","Allow all") : T("指定放行 · ","List · ") + policy.Count,
                    Down = d == null ? "—" : Size(d.Downloaded,false), Up = d == null ? "—" : Size(d.Uploaded,false),
                    Seen = d == null ? "—" : d.LastSeen.ToString("HH:mm:ss")
                });
            }
            string selected = Focused == null ? null : Focused.IP;
            BindList(peers,rows,x=>x.IP == selected);
            Get<TextBlock>("PeersEmpty").Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Selection();
        }

        void DrawEvents(RelayEvent[] events)
        {
            var rows = events.Reverse().Select(e=>new Row {
                IP = e.IP, Time = e.Time.ToString("HH:mm:ss"), Protocol = e.Protocol,
                Target = String.IsNullOrEmpty(e.Host) ? "—" : (e.Host.Contains(":") ? "["+e.Host+"]" : e.Host) + ":" + e.Port,
                Status = e.Result == "allowed" ? T("已放行","Allowed") : e.Result == "blocked" ? T("已拦截","Blocked") :
                         e.Result == "auth" ? T("认证失败","Auth failed") : T("连接失败","Failed"),
                Highlight = ColorOf(e.Result == "allowed" ? "#067359" : "#AF451F")
            }).ToList();
            var old = history.SelectedItem as Row;
            BindList(history,rows,x=>old != null && x.Time == old.Time && x.IP == old.IP && x.Target == old.Target);
            Get<TextBlock>("EventsEmpty").Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        static void BindList(ListView list,List<Row> rows,Func<Row,bool> selected)
        {
            var previous = list.ItemsSource as List<Row>;
            if (previous != null && previous.Count == rows.Count && previous.Zip(rows,(a,b) => a.Same(b)).All(equal=>equal))
                return;
            var viewer = list.Template == null ? null : FindScroll(list);
            double top = viewer == null ? 0 : viewer.VerticalOffset;
            list.ItemsSource = rows;
            list.SelectedItem = rows.FirstOrDefault(selected);
            if (viewer != null && top > 0) viewer.ScrollToVerticalOffset(top);
        }

        static ScrollViewer FindScroll(DependencyObject tree)
        {
            if (tree is ScrollViewer) return (ScrollViewer)tree;
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(tree);++i)
            {
                var viewer = FindScroll(VisualTreeHelper.GetChild(tree,i));
                if (viewer != null) return viewer;
            }
            return null;
        }
    }
}
