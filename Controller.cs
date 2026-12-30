using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FlClashFloat;

record Node(string Name, string Label, string Delay, bool Current, string? Provider = null)
{
    public string Source => Provider?.Replace("配置池-nanoPort", "nano").Replace("配置池-", "") ?? "djjc";
    public string ShortLabel => Provider == null ? Label : Controller.Display(Name[(Provider.Length + 2)..].TrimStart());
    public string RouteLabel => $"{Source} · {ShortLabel}";
}
record Group(string Name, string Now, Node[] Nodes)
{
    public string Label => Name == "GLOBAL" ? "GLOBAL  ·  全局代理" : Controller.Display(Name);
}
record Snapshot(string Mode, Group[] Groups)
{
    public Group? Route(int index)
    {
        if (Mode != "rule" || index is not (0 or 1)) return null;
        var name = index == 0 ? "Google 节点" : "普通节点";
        var legacy = index == 0 ? "Google专用" : "普通代理";
        return Groups.FirstOrDefault(g => g.Name == name) ?? Groups.FirstOrDefault(g => g.Name == legacy);
    }

    public bool HasSplitRoutes => Route(0) != null && Route(1) != null;

    public Node[] RouteNodes(int index, string filter)
    {
        if (!HasSplitRoutes || Route(index) is not Group route) return [];
        return route.Nodes.Where(n => n.Name is not ("DIRECT" or "REJECT" or "REJECT-DROP") &&
            n.Delay != "策略组" && !Groups.Any(g => g.Name == n.Name) &&
            (n.Current || n.RouteLabel.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    public Node? ResolveNode(Group group)
    {
        var seen = new HashSet<string>();
        while (seen.Add(group.Name))
        {
            if (Groups.FirstOrDefault(g => g.Name == group.Now) is not Group nested)
                return group.Nodes.FirstOrDefault(n => n.Name == group.Now);
            group = nested;
        }
        return null;
    }

    public Group? Primary => Choices.FirstOrDefault();

    // Only expose groups on the active GLOBAL chain. Editing another group
    // would succeed in the API without changing the global route.
    public Group[] Choices
    {
        get
        {
            if (Mode == "direct") return [];
            if (Mode != "global") return Groups.Where(g => g.Name != "GLOBAL").ToArray();
            var chain = new List<Group>();
            var next = "GLOBAL";
            while (Groups.FirstOrDefault(g => g.Name == next) is Group current && !chain.Contains(current))
            {
                chain.Add(current);
                next = current.Now;
            }
            return chain.ToArray();
        }
    }
    public Group? Pick(string? preferred) => Choices.FirstOrDefault(g => g.Name == preferred) ?? Primary;
}

enum Login { Auto, Secret, Basic }

sealed class Connection
{
    public Login Method { get; set; }
    public int Port { get; set; } = 9090;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string PreferencesFile { get; set; } = "";
    public static readonly string DefaultFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "com.follow", "clash", "shared_preferences.json");

    public static Connection FromPreferences(byte[] bytes)
    {
        using var prefs = JsonDocument.Parse(bytes);
        var root = prefs.RootElement;
        var config = root.TryGetProperty("flutter.config", out var value) ? value : root;
        using var settings = JsonDocument.Parse(config.ValueKind == JsonValueKind.String ? config.GetString()! : config.GetRawText());
        var patch = settings.RootElement.TryGetProperty("patchClashConfig", out var p) ? p : settings.RootElement;
        if (!patch.TryGetProperty("external-controller", out var controller))
            throw new InvalidDataException("无法识别配置，请改用手动密钥");
        var address = controller.GetString()?.Trim();
        if (string.IsNullOrEmpty(address)) throw new InvalidDataException("外部控制器未开启");
        if (!Uri.TryCreate(address.Contains("://") ? address : "http://" + address, UriKind.Absolute, out var uri)
            || uri.Scheme != "http" || uri.Host is not ("127.0.0.1" or "localhost")
            || uri.Port < 1 || uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0)
            throw new InvalidDataException("仅支持本机控制器 127.0.0.1");
        return new Connection { Method = Login.Secret, Port = uri.Port,
            Password = patch.TryGetProperty("secret", out var s) ? s.GetString() ?? "" : "" };
    }

    public Connection Resolve()
    {
        if (Method != Login.Auto) return this;
        string file = string.IsNullOrWhiteSpace(PreferencesFile) ? DefaultFile : PreferencesFile;
        return FromPreferences(File.ReadAllBytes(file));
    }

    public AuthenticationHeaderValue Authorization()
    {
        if (Port is < 1 or > 65535) throw new InvalidDataException("控制器端口应为 1 到 65535");
        if (Method == Login.Basic)
        {
            if (string.IsNullOrWhiteSpace(User) || User.Contains(':') || Password.Length == 0)
                throw new InvalidDataException("请填写有效的接口账号和密码");
            return new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + Password)));
        }
        if (Method != Login.Secret || string.IsNullOrWhiteSpace(Password) || Password.Any(char.IsControl))
            throw new InvalidDataException("缺少有效的控制器密钥");
        return new("Bearer", Password);
    }
}

sealed partial class Controller : IDisposable
{
    readonly HttpClient http;
    public static Controller Connect(Connection settings) =>
        new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false }, settings.Resolve());

    internal Controller(HttpMessageHandler handler, Connection settings)
    {
        var auth = settings.Authorization();
        http = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/"),
            Timeout = TimeSpan.FromSeconds(4) };
        http.DefaultRequestHeaders.Authorization = auth;
    }

    public static string Explain(Exception ex) => ex switch
    {
        InvalidDataException => ex.Message,
        FileNotFoundException or DirectoryNotFoundException => "未找到 FlClash 配置",
        UnauthorizedAccessException => "无法访问本机配置文件",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "认证失败 (401)，请核对密钥或账号",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "访问被拒绝 (403)，请检查权限",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "接口或代理组不存在 (404)",
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest } => "节点或代理组已变化 (400)",
        HttpRequestException { StatusCode: { } status } => $"控制器返回 HTTP {(int)status}",
        HttpRequestException => "连不上控制器，请核对端口",
        OperationCanceledException => "控制器响应超时",
        JsonException or KeyNotFoundException or InvalidOperationException => "配置或接口数据格式不匹配",
        _ => "连接中断，请检查连接设置"
    };

    public async Task Traffic(Action<long,long> update, CancellationToken token)
    {
        using var response = await http.GetAsync("traffic", HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token));
        while (true)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            var line = await reader.ReadLineAsync(deadline.Token) ?? throw new EndOfStreamException();
            using var item = JsonDocument.Parse(line);
            update(item.RootElement.GetProperty("up").GetInt64(), item.RootElement.GetProperty("down").GetInt64());
        }
    }

    public static string Display(string name)
    {
        // Windows fonts often show regional flags as two missing glyphs.
        var label = System.Text.RegularExpressions.Regex.Replace(name, @"^(?:\uD83C[\uDDE6-\uDDFF]){2}\s*", "");
        return label.Length == 0 ? name : label;
    }

    static string? ProviderOf(string name) => name.StartsWith("[配置池-", StringComparison.Ordinal) && name.IndexOf(']') is int end && end > 5
        ? name[1..end] : null;

    static bool Usable(string name)
    {
        var provider = ProviderOf(name);
        var label = Display(provider == null ? name : name[(provider.Length + 2)..].TrimStart());
        return name is not ("REJECT" or "REJECT-DROP") &&
            !new[] { "剩余流量", "距离下次重置", "套餐到期", "流量重置", "过期时间", "官网", "请使用最新代理工具", "倍率提示" }.Any(label.StartsWith);
    }

    public async Task<Snapshot> Read(CancellationToken token)
    {
        using var config = await http.GetFromJsonAsync<JsonDocument>("configs", token);
        var mode = config!.RootElement.GetProperty("mode").GetString()!.ToLowerInvariant();
        using var data = await http.GetFromJsonAsync<JsonDocument>("proxies", token);
        var proxies = data!.RootElement.GetProperty("proxies");
        var extraDelays = new Dictionary<string,string>();
        if (proxies.TryGetProperty("Google 节点", out _) || proxies.TryGetProperty("普通节点", out _) ||
            proxies.TryGetProperty("Google专用", out _) || proxies.TryGetProperty("普通代理", out _))
        {
            try
            {
                using var pools = await http.GetFromJsonAsync<JsonDocument>("providers/proxies", token);
                foreach (var pool in pools!.RootElement.GetProperty("providers").EnumerateObject())
                {
                    if (!pool.Name.StartsWith("配置池-") || !pool.Value.TryGetProperty("proxies", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                    foreach (var item in list.EnumerateArray())
                        if (item.TryGetProperty("name", out var key) && key.GetString() is string name)
                            extraDelays[name] = History(item);
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException) { }
        }
        string Delay(string name)
        {
            if (name == "DIRECT") return "直连";
            if (!proxies.TryGetProperty(name, out var proxy)) return extraDelays.GetValueOrDefault(name, "");
            if (proxy.TryGetProperty("all", out _)) return "策略组";
            return History(proxy);
        }
        static string History(JsonElement proxy)
        {
            if (!proxy.TryGetProperty("history", out var h) || h.ValueKind != JsonValueKind.Array || h.GetArrayLength() == 0 ||
                !h[h.GetArrayLength()-1].TryGetProperty("delay", out var delay) || delay.ValueKind != JsonValueKind.Number ||
                !delay.TryGetInt32(out int ms)) return "";
            return ms > 0 ? $"{ms} ms" : "超时";
        }
        var groups = new List<Group>();
        foreach (var p in proxies.EnumerateObject())
        {
            if (!p.Value.TryGetProperty("type", out var type) || !string.Equals(type.GetString(), "Selector", StringComparison.OrdinalIgnoreCase)
                || !p.Value.TryGetProperty("all", out var all) || all.ValueKind != JsonValueKind.Array) continue;
            string current = p.Value.GetProperty("now").GetString() ?? "";
            var nodes = all.EnumerateArray().Select(x => x.GetString()!)
                .Where(n => Usable(n) || n == current)
                .Select(n => new Node(n, Display(n), Delay(n), n == current, ProviderOf(n))).ToArray();
            groups.Add(new Group(p.Name, current, nodes));
        }
        return new Snapshot(mode, groups.ToArray());
    }

    public async Task<Snapshot> SelectRoute(int index, string node, CancellationToken token)
    {
        var before = await Read(token);
        if (before.Route(index) is not Group route || !before.RouteNodes(index, "").Any(n => n.Name == node))
            throw new InvalidDataException("模式或节点已变化，未提交切换");
        var result = await Select(route.Name, node, token);
        if (!result.HasSplitRoutes) throw new InvalidDataException("当前模式已变化，请检查实际出口");
        return result;
    }

    public async Task<Snapshot> Select(string group, string node, CancellationToken token)
    {
        using var response = await http.PutAsJsonAsync("proxies/" + Uri.EscapeDataString(group), new { name = node }, token);
        response.EnsureSuccessStatusCode();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt != 0) await Task.Delay(250 * attempt, token);
            var result = await Read(token);
            if (result.Groups.Any(g => g.Name == group && g.Now == node)) return result;
        }
        throw new InvalidDataException("内核未确认节点变化，请检查代理组");
    }

    public async Task<int> Delay(string node, CancellationToken token)
    {
        var url = Uri.EscapeDataString("https://www.gstatic.com/generate_204");
        var key = Uri.EscapeDataString(node);
        var endpoint = ProviderOf(node) is string pool
            ? $"providers/proxies/{Uri.EscapeDataString(pool)}/{key}/healthcheck"
            : $"proxies/{key}/delay";
        using var response = await http.GetAsync($"{endpoint}?url={url}&timeout=3500", token);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: token);
        if (body?.RootElement.TryGetProperty("delay", out var value) != true ||
            !value.TryGetInt32(out var delay) || delay <= 0)
            throw new InvalidDataException("内核没有返回节点延迟");
        return delay;
    }

    public async Task<Snapshot> ChangeMode(string mode, CancellationToken token)
    {
        using var response = await http.PatchAsJsonAsync("configs", new { mode }, token);
        response.EnsureSuccessStatusCode();
        var result = await Read(token);
        if (result.Mode != mode) throw new InvalidDataException("内核未确认模式变化");
        return result;
    }

    public void Dispose() => http.Dispose();
}
