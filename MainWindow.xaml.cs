using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace FlClashFloat;

public partial class MainWindow : Window
{
    static readonly string Position = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlClashFloat", "position.json");
    CancellationTokenSource shutdown = new();
    Connection connection = ConnectionStore.Load();
    Task running = Task.CompletedTask;
    bool changingConnection;
    (string Group, string Node, DateTime Until)? lastChoice;
    Controller? client;
    Snapshot? state;
    Node[] visibleNodes = [];
    bool refreshing, writing, rendering, above;
    string? group;
    DateTime messageUntil;

    [STAThread]
    public static void Main()
    {
        using var single = new Mutex(true, @"Local\FlClashFloat.v1", out var first);
        if (!first)
        {
            foreach (var old in Process.GetProcessesByName("FlClashFloat"))
            {
                using (old)
                {
                    if (old.Id == Environment.ProcessId) continue;
                    try
                    {
                        if (old.MainModule?.FileVersionInfo is { FileMajorPart: 1, FileMinorPart: < 2 })
                            MessageBox.Show("旧版悬浮窗仍在运行。退出旧小窗后再启动新版，无需关闭 FlClash。", "FlClash 悬浮窗 1.2");
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                }
            }
            return;
        }
        new Application().Run(new MainWindow());
    }

    public MainWindow()
    {
        InitializeComponent();
        Controls.IsEnabled = false;
        Left = Top = 0;
        Loaded += (_, _) => { InitDisplay(); Restore(); running = Run(shutdown.Token); };
        Closed += (_, _) => { shutdown.Cancel(); DisposeDisplay(); };
    }


    async void Configure(object sender, RoutedEventArgs e)
    {
        if (writing || changingConnection) return;
        changingConnection = true;
        try
        {
            var dialog = new ConnectionWindow(connection) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            shutdown.Cancel();
            await running;
            if (!IsLoaded) return;
            shutdown.Dispose();
            shutdown = new();
            connection = dialog.Result;
            client = null;
            state = null;
            lastChoice = null;
            messageUntil = default;
            Controls.IsEnabled = false;
            Search.Clear();
            Feedback.Text = "正在重新连接…";
            running = Run(shutdown.Token);
        }
        finally { changingConnection = false; }
    }

    async Task Run(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var api = Controller.Connect(connection);
                using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
                client = api;
                var stream = StreamRates(api, session.Token);
                try
                {
                    while (!session.IsCancellationRequested)
                    {
                        if (!writing)
                        {
                            refreshing = true;
                            try { Render(await api.Read(session.Token)); }
                            finally { refreshing = false; }
                        }
                        await Task.Delay(5000, session.Token);
                    }
                }
                finally
                {
                    session.Cancel();
                    try { await stream; } catch (Exception) when (session.IsCancellationRequested) { }
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                client = null;
                state = null;
                lastChoice = null;
                foreach (var field in new[] { Down, Up })
                {
                    field.Text = "--";
                    System.Windows.Automation.AutomationProperties.SetName(field, field == Down ? "下载离线" : "上传离线");
                }
                DownUnit.Text = UpUnit.Text = "KB/s";
                Dot.Fill = Brushes.Orange;
                ModeLabel.Text = "重连中";
                Current.Text = Controller.Explain(ex);
                Toggle.ToolTip = Current.Text + " · 点击展开连接设置";
                RouteBoard.Visibility = Visibility.Collapsed;
                RoutingHint.Text = "未连接，无法确认当前出口";
                Groups.ItemsSource = null;
                visibleNodes = [];
                Nodes.Children.Clear();
                Controls.IsEnabled = false;
                Feedback.Text = Current.Text + "。点击“连接设置”检查配置。";
                try { await Task.Delay(2500, token); } catch (OperationCanceledException) { return; }
            }
            catch (Exception) when (token.IsCancellationRequested) { return; }
        }
    }

    async Task StreamRates(Controller api, CancellationToken token)
    {
        // A missing streaming endpoint must not disable the working node controls.
        while (!token.IsCancellationRequested)
        {
            try { await api.Traffic(Speed, token); }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                Down.Text = Up.Text = "--";
                Dot.Fill = Brushes.Orange;
                System.Windows.Automation.AutomationProperties.SetName(Down, "下载暂不可用");
                System.Windows.Automation.AutomationProperties.SetName(Up, "上传暂不可用");
                await Task.Delay(3000, token);
            }
        }
    }

    static void Rate(long value, TextBlock number, TextBlock unit)
    {
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s", "TB/s"];
        double rate = Math.Max(0, value);
        int i = 0;
        while (rate >= 1024 && i < units.Length - 1) { rate /= 1024; i++; }
        number.Text = rate.ToString(i == 0 || rate >= 100 ? "0" : rate >= 10 ? "0.0" : "0.00");
        unit.Text = units[i];
        System.Windows.Automation.AutomationProperties.SetName(number,
            $"{(number.Name == "Down" ? "下载" : "上传")} {number.Text} {unit.Text}");
    }

    void Speed(long up, long down)
    {
        Rate(up, Up, UpUnit);
        Rate(down, Down, DownUnit);
        Dot.Fill = new SolidColorBrush(Color.FromRgb(89, 230, 180));
    }

    void Render(Snapshot next)
    {
        rendering = true;
        if (state?.Mode != next.Mode)
        {
            group = null;
            lastChoice = null;
            messageUntil = default;
            GoogleNode.IsDropDownOpen = NormalNode.IsDropDownOpen = false;
            Search.Clear();
        }
        state = next;
        var active = next.Pick(group);
        ModeLabel.Text = next.Mode switch { "global" => "全局", "rule" => "规则", "direct" => "直连", _ => next.Mode };
        Current.Text = next.Mode == "direct" ? "直连 · 不使用代理" : active == null ? "暂无手动代理组" :
            next.Mode == "global" ? Controller.Display(next.Choices.Last().Now) :
            Controller.Display(active.Now) + " · " + Controller.Display(active.Name);
        if (next.HasSplitRoutes) Current.Text = "Google / 普通 · 双路分流";
        Toggle.ToolTip = next.HasSplitRoutes
            ? $"Google：{next.ResolveNode(next.Route(0)!)?.RouteLabel}\n普通：{next.ResolveNode(next.Route(1)!)?.RouteLabel}"
            : Current.Text + "  ·  点击切换";
        Global.IsChecked = next.Mode == "global";
        Direct.IsChecked = next.Mode == "direct";
        Rule.IsChecked = next.Mode == "rule";
        Controls.IsEnabled = !writing;
        var choices = next.Choices;
        if (!Groups.Items.Cast<Group>().Select(g => g.Name).SequenceEqual(choices.Select(g => g.Name)))
            Groups.ItemsSource = choices;
        group = active?.Name;
        Groups.SelectedIndex = Array.FindIndex(choices, g => g.Name == group);
        Groups.IsEnabled = Search.IsEnabled = Scroll.IsEnabled = next.Mode != "direct" && group != null;
        RoutingHint.Text = next.Mode switch
        {
            "global" => "全局：由 GLOBAL 统一选路，不按网站分流。",
            "direct" => "直连：不使用代理节点。",
            _ when next.HasSplitRoutes => "Google 和 Antigravity 走 Google 节点，其余需代理的连接走普通节点。",
            _ => "规则：按当前配置的代理组分流。"
        };
        GroupPicker.Visibility = next.HasSplitRoutes || next.Mode == "direct" || (next.Mode == "global" && choices.Length == 1)
            ? Visibility.Collapsed : Visibility.Visible;
        SearchArea.Visibility = next.Mode == "direct" ? Visibility.Collapsed : Visibility.Visible;
        RouteBoard.Visibility = next.HasSplitRoutes ? Visibility.Visible : Visibility.Collapsed;
        Scroll.Visibility = next.HasSplitRoutes || next.Mode == "direct" ? Visibility.Collapsed : Visibility.Visible;
        if (next.HasSplitRoutes) RenderRoutes();
        rendering = false;
        if (lastChoice is { } previous && !writing)
        {
            if (previous.Until < DateTime.UtcNow) lastChoice = null;
            else if (!next.Groups.Any(g => g.Name == previous.Group && g.Now == previous.Node))
            {
                Feedback.Text = "节点在切换后又发生变化，请检查 FlClash 配置刷新或其他控制端。";
                messageUntil = DateTime.UtcNow.AddSeconds(12);
                lastChoice = null;
            }
        }
        ShowNodes();
    }

    readonly bool[] testing = new bool[2];
    ComboBox[] RouteBoxes => [GoogleNode, NormalNode];
    TextBlock[] Delays => [GoogleDelay, NormalDelay];
    Button[] Tests => [TestGoogle, TestNormal];

    void RenderRoutes()
    {
        if (state is not { HasSplitRoutes: true }) return;
        for (int i = 0; i < 2; i++)
        {
            var box = RouteBoxes[i];
            var route = state.Route(i)!;
            var node = state.ResolveNode(route);
            var options = state.RouteNodes(i, Search.Text.Trim());
            if (!box.IsDropDownOpen || writing)
            {
                if (!options.Any(n => n.Name == route.Now))
                {
                    var status = new Node(route.Now, $"跟随 {route.Now} · {node?.ShortLabel}", "策略组", true);
                    options = options.Prepend(status).ToArray();
                }
                if (!box.Items.Cast<Node>().SequenceEqual(options)) box.ItemsSource = options;
                box.SelectedValue = route.Now;
            }
            box.ToolTip = $"{route.Name}：{node?.RouteLabel ?? route.Now}";
            Tests[i].IsEnabled = !testing[i] && node != null;
            if (!testing[i]) Delays[i].Text = string.IsNullOrEmpty(node?.Delay) ? "--" : node.Delay;
        }
    }

    void ShowNodes()
    {
        if (state == null || !Panel.IsVisible) return;
        if (state.HasSplitRoutes)
        {
            if (visibleNodes.Length != 0)
            {
                Nodes.Children.Clear();
                visibleNodes = [];
            }
            if (!writing && DateTime.UtcNow >= messageUntil)
                Feedback.Text = Search.Text.Trim().Length == 0 ? "选择节点立即切换对应组，仅影响新连接。" : "已筛选两组节点，当前选择始终保留。";
            return;
        }
        var selected = state.Groups.FirstOrDefault(g => g.Name == group);
        string filter = Search.Text.Trim();
        Node[] items = state.Mode == "direct" || selected == null ? [] :
            selected.Nodes.Where(n => n.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => n.Current).ToArray();
        if (!visibleNodes.SequenceEqual(items))
        {
            visibleNodes = items;
            Nodes.Children.Clear();
            var template = (DataTemplate)Nodes.Resources["NodeRow"];
            foreach (var item in items)
            {
                var button = (Button)template.LoadContent();
                button.DataContext = item;
                Nodes.Children.Add(button);
            }
        }
        if (writing || DateTime.UtcNow < messageUntil) return;
        Feedback.Text = state.Mode == "direct" ? "直连中，切至全局或规则后可选节点" :
            selected == null ? "没有可手动切换的代理组，请检查订阅或使用全局模式" :
            items.Length == 0 ? "没有匹配的节点" :
            state.Mode == "rule" ? "规则按域名分流，选择仅影响本组" :
            selected.Name != "GLOBAL" ? "当前全局线路使用此组，选择将影响新连接" :
            $"{items.Length} 个选项  ·  延迟取自 FlClash 最近一次测速";
    }

    void GroupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rendering || Groups.SelectedItem is not Group g) return;
        group = g.Name;
        lastChoice = null;
        Search.Clear();
        messageUntil = default;
        Scroll.ScrollToTop();
        if (state != null) Render(state);
    }

    async void RouteChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rendering || writing || sender is not ComboBox { SelectedItem: Node item } box) return;
        int index = box == GoogleNode ? 0 : 1;
        if (state?.Route(index) is not Group route || route.Now == item.Name || !state.HasSplitRoutes) return;
        if (await Apply(a => a.SelectRoute(index, item.Name, shutdown.Token),
            $"已确认 {route.Name} · {item.RouteLabel}"))
            lastChoice = (route.Name, item.Name, DateTime.UtcNow.AddSeconds(20));
    }

    string? TestTarget(int index) => state?.Route(index) is Group route && state.HasSplitRoutes
        ? state.ResolveNode(route)?.Name : null;

    async void TestRoute(object sender, RoutedEventArgs e)
    {
        int index = sender == TestGoogle ? 0 : 1;
        if (client is not { } api || TestTarget(index) is not string node || writing || testing[index]) return;
        var delay = Delays[index];
        testing[index] = true;
        Tests[index].IsEnabled = false;
        delay.Text = "测试中";
        try
        {
            var ms = await api.Delay(node, shutdown.Token);
            if (client != api || node != TestTarget(index)) return;
            delay.Text = $"{ms} ms";
            Feedback.Text = $"{Controller.Display(node)} 延迟 {ms} ms";
        }
        catch (Exception ex)
        {
            if (client != api || node != TestTarget(index) || shutdown.IsCancellationRequested) return;
            delay.Text = "失败";
            Feedback.Text = $"测速失败：{Controller.Explain(ex)}";
        }
        finally
        {
            testing[index] = false;
            if (client != api || node != TestTarget(index)) delay.Text = "--";
            Tests[index].IsEnabled = TestTarget(index) != null;
            messageUntil = DateTime.UtcNow.AddSeconds(7);
        }
    }

    void Filter(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        if (rendering) return;
        if (state?.HasSplitRoutes == true)
        {
            rendering = true;
            try { RenderRoutes(); }
            finally { rendering = false; }
        }
        messageUntil = default;
        Scroll.ScrollToTop();
        ShowNodes();
    }

    async Task<bool> Apply(Func<Controller,Task<Snapshot>> change, string success)
    {
        if (client is not { } api || writing || changingConnection) return false;
        writing = true;
        lastChoice = null;
        ConnectionButton.IsEnabled = false;
        Controls.IsEnabled = false;
        Feedback.Text = "正在切换…";
        try
        {
            while (refreshing) await Task.Delay(50, shutdown.Token);
            if (client != api) return false;
            var result = await change(api);
            if (client != api) return false;
            Search.Clear();
            Render(result);
            Scroll.ScrollToTop();
            Feedback.Text = success;
            return true;
        }
        catch (Exception) when (shutdown.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (state != null) Render(state);
            Feedback.Text = "未切换：" + Controller.Explain(ex);
            return false;
        }
        finally
        {
            writing = false;
            messageUntil = DateTime.UtcNow.AddSeconds(9);
            ConnectionButton.IsEnabled = true;
            Controls.IsEnabled = state != null;
        }
    }

    async void ModeClick(object sender, RoutedEventArgs e)
    {
        string mode = (string)((RadioButton)sender).Tag;
        if (state?.Mode != mode) await Apply(a => a.ChangeMode(mode, shutdown.Token), "模式已切换 · 已从内核确认");
    }

    async void NodeClick(object sender, RoutedEventArgs e)
    {
        if (group is not { } g || ((Button)sender).DataContext is not Node n || state == null) return;
        if (await Apply(a => a.Select(g, n.Name, shutdown.Token),
            $"已确认 {n.Label} · {Controller.Display(g)}。仅影响匹配的新连接"))
            lastChoice = (g, n.Name, DateTime.UtcNow.AddSeconds(20));
    }

    Rect WorkArea()
    {
        var screen = Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        var r = screen.WorkingArea;
        return Rect.Transform(new Rect(r.X, r.Y, r.Width, r.Height),
            PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice);
    }

    void Clamp()
    {
        var r = WorkArea();
        Left = Math.Clamp(Left, r.Left, Math.Max(r.Left, r.Right - Width));
        Top = Math.Clamp(Top, r.Top, Math.Max(r.Top, r.Bottom - ActualHeight));
    }

    void Restore()
    {
        try
        {
            if (JsonSerializer.Deserialize<double[]>(File.ReadAllBytes(Position)) is [var x, var y]
                && double.IsFinite(x) && double.IsFinite(y))
            {
                Left = x; Top = y; Clamp(); return;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        ResetPosition(this, new RoutedEventArgs());
    }

    void SavePosition()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Position)!);
            File.WriteAllBytes(Position, JsonSerializer.SerializeToUtf8Bytes(new[] { Left, Top + (above ? Panel.DesiredSize.Height : 0) }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void ResetPosition(object sender, RoutedEventArgs e)
    {
        if (Panel.IsVisible) TogglePanel(sender, e);
        Left = SystemParameters.WorkArea.Right - Width - 22;
        Top = SystemParameters.WorkArea.Top + 84;
        Clamp();
        SavePosition();
    }

    void MoveBar(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        DragMove();
        Clamp();
        SavePosition();
    }

    void TogglePanel(object sender, RoutedEventArgs e)
    {
        var area = WorkArea();
        double anchor = Top + (above ? Panel.DesiredSize.Height : 0);
        bool open = !Panel.IsVisible;
        Scroll.Height = Math.Clamp(area.Height - 448, 66, 231);
        Panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Arrow.RenderTransform = new RotateTransform(open ? 180 : 0);
        UpdateLayout();
        above = open && anchor + ActualHeight > area.Bottom && anchor - Panel.DesiredSize.Height >= area.Top;
        Grid.SetRow(Panel, above ? 0 : 1);
        Grid.SetRow(Bar, above ? 1 : 0);
        Top = anchor - (above ? Panel.DesiredSize.Height : 0);
        Clamp();
        if (open)
        {
            Search.Clear();
            if (state != null) Render(state);
            Scroll.ScrollToTop();
            Search.Focus();
        }
        else Toggle.Focus();
    }

    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Panel.IsVisible && !Groups.IsDropDownOpen &&
            !RouteBoxes.Any(b => b.IsDropDownOpen)) TogglePanel(sender, e);
        if (e.Key == Key.Enter && Search.IsKeyboardFocused && Nodes.Children.Count == 1 && !string.IsNullOrWhiteSpace(Search.Text))
        {
            e.Handled = true;
            NodeClick(Nodes.Children[0], e);
        }
    }

    void OpenApp(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = Process.GetProcessesByName("FlClash").FirstOrDefault()?.MainModule?.FileName;
            path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FlClash", "FlClash.exe");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception) { MessageBox.Show("找不到 FlClash.exe", Title); }
    }

    void Quit(object sender, RoutedEventArgs e) => Close();
}
