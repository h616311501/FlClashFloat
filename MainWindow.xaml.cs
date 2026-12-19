using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
    readonly CancellationTokenSource shutdown = new();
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
        if (!first) return;
        new Application().Run(new MainWindow());
    }

    public MainWindow()
    {
        InitializeComponent();
        Controls.IsEnabled = false;
        Left = Top = 0;
        Loaded += (_, _) => { Restore(); _ = Run(shutdown.Token); };
        Closed += (_, _) => shutdown.Cancel();
    }

    async Task Run(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var api = Controller.Connect();
                using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
                client = api;
                var stream = api.Traffic(Speed, session.Token);
                try
                {
                    while (!stream.IsCompleted)
                    {
                        if (!writing)
                        {
                            refreshing = true;
                            try { Render(await api.Read(session.Token)); }
                            finally { refreshing = false; }
                        }
                        await Task.WhenAny(stream, Task.Delay(5000, session.Token));
                        token.ThrowIfCancellationRequested();
                    }
                    await stream;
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
                foreach (var field in new[] { Down, Up })
                {
                    field.Text = "--";
                    System.Windows.Automation.AutomationProperties.SetName(field, field == Down ? "下载离线" : "上传离线");
                }
                DownUnit.Text = UpUnit.Text = "KB/s";
                Dot.Fill = Brushes.Orange;
                ModeLabel.Text = "重连中";
                Current.Text = ex switch {
                    InvalidDataException => "请启用本机控制器和密钥",
                    HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "控制器密钥不匹配",
                    _ => "未连接 FlClash"
                };
                Toggle.ToolTip = "检查 FlClash 是否运行、常规 > 外部控制器是否已开启";
                Groups.ItemsSource = null;
                visibleNodes = [];
                Nodes.Children.Clear();
                Controls.IsEnabled = false;
                Feedback.Text = "请检查 FlClash → 工具 → 常规 → 外部控制器";
                try { await Task.Delay(2500, token); } catch (OperationCanceledException) { return; }
            }
            catch (Exception) when (token.IsCancellationRequested) { return; }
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
        if (state?.Mode != next.Mode) group = null;
        state = next;
        var active = next.Primary;
        ModeLabel.Text = next.Mode switch { "global" => "全局", "rule" => "规则", "direct" => "直连", _ => next.Mode };
        Current.Text = next.Mode == "direct" ? "直连 · 不使用代理" : active == null ? "暂无手动代理组" :
            (next.Mode == "rule" ? Controller.Display(active.Name) + " · " : "") + Controller.Display(active.Now);
        Toggle.ToolTip = Current.Text + "  ·  点击切换";
        Global.IsChecked = next.Mode == "global";
        Direct.IsChecked = next.Mode == "direct";
        Rule.IsChecked = next.Mode == "rule";
        Controls.IsEnabled = !writing;
        var choices = next.Groups.Where(g => next.Mode != "rule" || g.Name != "GLOBAL").ToArray();
        if (!Groups.Items.Cast<Group>().Select(g => g.Name).SequenceEqual(choices.Select(g => g.Name)))
            Groups.ItemsSource = choices;
        var selected = choices.FirstOrDefault(g => g.Name == group) ?? active ?? choices.FirstOrDefault();
        group = selected?.Name;
        Groups.SelectedIndex = Array.FindIndex(choices, g => g.Name == group);
        Groups.IsEnabled = Search.IsEnabled = Scroll.IsEnabled = next.Mode != "direct" && group != null;
        rendering = false;
        ShowNodes();
    }

    void ShowNodes()
    {
        if (state == null || !Panel.IsVisible) return;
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
            selected == null ? "没有可手动切换的代理组" :
            items.Length == 0 ? "没有匹配的节点" :
            state.Mode == "rule" ? "规则按域名分流，选择仅影响本组" :
            selected.Name != "GLOBAL" ? "仅更改本组，不改变 GLOBAL 的选择" :
            $"{items.Length} 个选项  ·  延迟取自 FlClash 最近一次测速";
    }

    void GroupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rendering || Groups.SelectedItem is not Group g) return;
        group = g.Name;
        Search.Clear();
        messageUntil = default;
        Scroll.ScrollToTop();
        ShowNodes();
    }

    void Filter(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        messageUntil = default;
        Scroll.ScrollToTop();
        ShowNodes();
    }

    async Task Apply(Func<Controller,Task<Snapshot>> change, string success)
    {
        if (client is not { } api || writing) return;
        writing = true;
        Controls.IsEnabled = false;
        Feedback.Text = "正在切换…";
        try
        {
            while (refreshing) await Task.Delay(50, shutdown.Token);
            if (client != api) return;
            var result = await change(api);
            if (client != api) return;
            Search.Clear();
            Render(result);
            Scroll.ScrollToTop();
            Feedback.Text = success;
        }
        catch (Exception) when (shutdown.IsCancellationRequested) { }
        catch (Exception)
        {
            if (state != null) Render(state);
            Feedback.Text = "未确认切换成功，正在重新获取状态";
        }
        finally
        {
            writing = false;
            messageUntil = DateTime.UtcNow.AddSeconds(3);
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
        if (group is { } g && ((Button)sender).DataContext is Node n)
            await Apply(a => a.Select(g, n.Name, shutdown.Token), "已选中：" + n.Label);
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
        Scroll.Height = Math.Clamp(area.Height - 290, 66, 231);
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
            group = state?.Primary?.Name;
            Search.Clear();
            if (state != null) Render(state);
            Scroll.ScrollToTop();
            Search.Focus();
        }
        else Toggle.Focus();
    }

    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Panel.IsVisible && !Groups.IsDropDownOpen) TogglePanel(sender, e);
        if (e.Key == Key.Enter && Search.IsKeyboardFocused && Nodes.Children.Count == 1 && !string.IsNullOrWhiteSpace(Search.Text))
        {
            e.Handled = true;
            NodeClick(Nodes.Children[0], e);
        }
    }

    void OpenApp(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles), "FlClash", "FlClash.exe")) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { MessageBox.Show("找不到 FlClash.exe", Title); }
    }

    void Quit(object sender, RoutedEventArgs e) => Close();
}
