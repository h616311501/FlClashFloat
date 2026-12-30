using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FlClashFloat;

public partial class MainWindow
{
    async void DirectApps(object sender, RoutedEventArgs e)
    {
        if (writing || changingConnection) return;
        try
        {
            if (connection.Method != Login.Auto || !string.IsNullOrWhiteSpace(connection.PreferencesFile))
                throw new InvalidDataException("此功能仅适用于本机默认 FlClash 连接。");
            var folder = Path.GetDirectoryName(Connection.DefaultFile)!;
            var candidates = Directory.EnumerateFiles(Path.Combine(folder, "scripts"), "*.js")
                .Where(file => {
                    var body = File.ReadAllText(file);
                    return body.Contains("directProcesses = [") && body.Contains("Google 节点") && body.Contains("普通节点");
                }).Take(2).ToArray();
            if (candidates.Length != 1)
                throw new InvalidDataException("需要唯一的兼容双路分流脚本，未修改任何文件。");
            var path = candidates[0];
            using var preferences = JsonDocument.Parse(File.ReadAllBytes(Connection.DefaultFile));
            using var current = JsonDocument.Parse(preferences.RootElement.GetProperty("flutter.config").GetString()!);
            long profileId = current.RootElement.GetProperty("currentProfileId").GetInt64();
            var script = File.ReadAllText(path);
            var match = Regex.Match(script, @"(?m)^\s*(?:var|const|let) directProcesses = (\[.*\]);");
            if (!match.Success) throw new InvalidDataException("未找到当前分流脚本中的应用名单。");
            var initial = JsonSerializer.Deserialize<string[]>(match.Groups[1].Value)!;
            var items = new SortedSet<string>(initial, StringComparer.OrdinalIgnoreCase);
            var panel = new DockPanel { Margin = new Thickness(18) };
            var win = new Window { Owner = this, Title = "不进入代理的应用", Width = 465, Height = 435,
                MinHeight = 330, MinWidth = 415, WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel };
            var note = new TextBlock { Text = "按进程名直连 · 双路规则模式\n同名程序都会直连。全局模式不执行此名单；开启 TUN 时仍可能先经过虚拟网卡。保存会重载规则，仅影响新连接。",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12) };
            DockPanel.SetDock(note, Dock.Top);
            panel.Children.Add(note);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,12,0,0) };
            DockPanel.SetDock(buttons, Dock.Bottom);
            panel.Children.Add(buttons);
            var list = new ListBox { SelectionMode = SelectionMode.Extended, ItemsSource = items.ToArray() };
            panel.Children.Add(list);
            void AddButton(string title, RoutedEventHandler action)
            {
                var b = new Button { Content = title, Padding = new Thickness(10,6,10,6), Margin = new Thickness(0,0,7,0) };
                b.Click += action;
                buttons.Children.Add(b);
            }
            AddButton("添加程序…", (_, _) => {
                var picker = new OpenFileDialog { Filter = "应用程序 (*.exe)|*.exe", Multiselect = true, CheckFileExists = true };
                if (picker.ShowDialog(win) != true) return;
                foreach (string file in picker.FileNames)
                {
                    var name = Path.GetFileName(file);
                    if (Regex.IsMatch(name, @"(?i)^[\p{L}\p{N}_ .()+-]+\.exe$")) items.Add(name);
                    else MessageBox.Show(win, "此名称包含不支持的字符：" + name);
                }
                list.ItemsSource = items.ToArray();
            });
            AddButton("移除选中", (_, _) => {
                foreach (var name in list.SelectedItems.Cast<string>().ToArray()) items.Remove(name);
                list.ItemsSource = items.ToArray();
            });
            AddButton("取消", (_, _) => win.DialogResult = false);
            AddButton("保存并应用", (_, _) => win.DialogResult = true);
            if (win.ShowDialog() != true || items.SetEquals(initial)) return;
            var json = JsonSerializer.Serialize(items.ToArray());
            var next = script.Remove(match.Groups[1].Index, match.Groups[1].Length).Insert(match.Groups[1].Index, json);
            var ok = await Apply(a => a.SaveDirectApps(folder, path, profileId, script, next, initial, items.ToArray(), shutdown.Token),
                $"已应用 {items.Count} 个直连程序，仅对新连接生效");
            MessageBox.Show(this, ok ? Feedback.Text : "未确认名单生效：" + Feedback.Text, "不进入代理的应用");
        }
        catch (Exception ex) { MessageBox.Show(this, Controller.Explain(ex), "不进入代理的应用"); }
    }
}

sealed partial class Controller
{
    async Task<string[]> ActiveRules(CancellationToken ct)
    {
        using var data = await http.GetFromJsonAsync<JsonDocument>("rules", ct);
        var list = data!.RootElement.GetProperty("rules").EnumerateArray();
        return list.TakeWhile(r => r.GetProperty("type").GetString() == "ProcessName" &&
            r.GetProperty("proxy").GetString() == "DIRECT").Select(r => r.GetProperty("payload").GetString()!).ToArray();
    }

    public async Task<Snapshot> SaveDirectApps(string folder, string path, long profileId, string oldScript, string newScript,
        string[] oldList, string[] newList, CancellationToken ct)
    {
        using var prefs = JsonDocument.Parse(File.ReadAllBytes(Connection.DefaultFile));
        using var config = JsonDocument.Parse(prefs.RootElement.GetProperty("flutter.config").GetString()!);
        var settings = config.RootElement.GetProperty("patchClashConfig");
        var before = await Read(ct);
        if (config.RootElement.GetProperty("currentProfileId").GetInt64() != profileId ||
            !before.HasSplitRoutes || before.Mode != "rule" || File.ReadAllText(path) != oldScript)
            throw new InvalidDataException("请保持 双路规则模式，名单变化后请重新打开。");
        var raw = File.ReadAllText(Path.Combine(folder, "config.yaml"));
        using var live = await http.GetFromJsonAsync<JsonDocument>("configs", ct);
        var tun = live!.RootElement.GetProperty("tun").GetProperty("enable").GetBoolean();
        if (!raw.Contains("MATCH,普通节点") || !raw.Contains("google.com,Google 节点") ||
            tun != settings.GetProperty("tun").GetProperty("enable").GetBoolean() ||
            !Regex.IsMatch(raw, "(?m)^mode: *[\"']?rule[\"']? *\\r?$") ||
            !Regex.IsMatch(raw, @"(?m)^rules:\s*$"))
            throw new InvalidDataException("运行配置不一致，未更改名单。");
        var active = await ActiveRules(ct);
        if (active.Except(oldList, StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException("发现其他直连规则，未覆盖。");
        string Payload(string[] entries)
        {
            var lines = raw.Replace("\r\n", "\n").Split('\n').ToList();
            int pos = lines.FindIndex(l => l.TrimEnd() == "rules:") + 1;
            if (pos == 0) throw new InvalidDataException("没有可用的规则列表");
            while (pos < lines.Count)
            {
                var rule = lines[pos].Trim().TrimStart('-').Trim().Trim('"', '\'');
                if (!rule.StartsWith("PROCESS-NAME,", StringComparison.OrdinalIgnoreCase) || !rule.EndsWith(",DIRECT")) break;
                lines.RemoveAt(pos);
            }
            lines.InsertRange(pos, entries.Select(n => "  - 'PROCESS-NAME," + n + ",DIRECT'"));
            return string.Join("\n", lines);
        }
        var candidate = Payload(newList);
        var previous = Payload(active);
        var picks = before.Groups.Where(g => g.Name is "Google 节点" or "普通节点" or "GLOBAL").ToArray();
        async Task<Snapshot> Reload(string payload, string[] expected, CancellationToken token)
        {
            using var res = await http.PutAsJsonAsync("configs?force=false", new { payload }, token);
            res.EnsureSuccessStatusCode();
            var snapshot = await Read(token);
            foreach (var pick in picks)
                if (!snapshot.Groups.Any(g => g.Name == pick.Name && g.Now == pick.Now))
                    snapshot = await Select(pick.Name, pick.Now, token);
            using var current = await http.GetFromJsonAsync<JsonDocument>("configs", token);
            if (snapshot.Mode != "rule" || !snapshot.HasSplitRoutes ||
                current!.RootElement.GetProperty("tun").GetProperty("enable").GetBoolean() != tun ||
                !(await ActiveRules(token)).SequenceEqual(expected, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("内核未确认直连规则");
            return snapshot;
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, newScript, new UTF8Encoding(false));
        try
        {
            var result = await Reload(candidate, newList, ct);
            if (File.ReadAllText(path) != oldScript) throw new InvalidDataException("脚本已变化");
            File.Replace(temp, path, path + ".direct.bak");
            return result;
        }
        catch
        {
            try { await Reload(previous, active, CancellationToken.None); }
            catch { throw new InvalidDataException("重载未确认，恢复也未确认，请检查 FlClash 状态。"); }
            throw;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
