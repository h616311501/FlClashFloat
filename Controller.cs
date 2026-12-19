using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FlClashFloat;

record Node(string Name, string Label, string Delay, bool Current);
record Group(string Name, string Now, Node[] Nodes)
{
    public string Label => Name == "GLOBAL" ? "GLOBAL  ·  全局代理" : Controller.Display(Name);
}
record Snapshot(string Mode, Group[] Groups)
{
    public Group? Primary => Mode == "global" ? Groups.FirstOrDefault(g => g.Name == "GLOBAL")
        : Groups.FirstOrDefault(g => g.Name != "GLOBAL");
}

sealed class Controller : IDisposable
{
    readonly HttpClient http;
    static readonly string Preferences = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "com.follow", "clash", "shared_preferences.json");

    public static Controller Connect()
    {
        using var prefs = JsonDocument.Parse(File.ReadAllBytes(Preferences));
        using var settings = JsonDocument.Parse(prefs.RootElement.GetProperty("flutter.config").GetString()!);
        var patch = settings.RootElement.GetProperty("patchClashConfig");
        var secret = patch.GetProperty("secret").GetString();
        if (!IPEndPoint.TryParse(patch.GetProperty("external-controller").GetString() ?? "", out var endpoint)
            || !endpoint.Address.Equals(IPAddress.Loopback) || endpoint.Port == 0 || string.IsNullOrWhiteSpace(secret))
            throw new InvalidDataException("请启用本机控制器和密钥");
        return new Controller(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }, endpoint.Port, secret);
    }

    internal Controller(HttpMessageHandler handler, int port, string secret)
    {
        http = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = TimeSpan.FromSeconds(4) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
    }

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

    static bool Usable(string name) => name != "REJECT" && name != "REJECT-DROP" &&
        !new[] { "剩余流量", "距离下次重置", "套餐到期", "流量重置", "过期时间" }.Any(Display(name).StartsWith);

    public async Task<Snapshot> Read(CancellationToken token)
    {
        using var config = await http.GetFromJsonAsync<JsonDocument>("configs", token);
        var mode = config!.RootElement.GetProperty("mode").GetString()!.ToLowerInvariant();
        using var data = await http.GetFromJsonAsync<JsonDocument>("proxies", token);
        var proxies = data!.RootElement.GetProperty("proxies");
        string Delay(string name)
        {
            if (name == "DIRECT") return "直连";
            if (!proxies.TryGetProperty(name, out var proxy)) return "";
            if (proxy.TryGetProperty("all", out _)) return "策略组";
            if (!proxy.TryGetProperty("history", out var h) || h.GetArrayLength() == 0) return "";
            int ms = h[h.GetArrayLength()-1].GetProperty("delay").GetInt32();
            return ms > 0 ? $"{ms} ms" : "超时";
        }
        var groups = new List<Group>();
        foreach (var p in proxies.EnumerateObject())
        {
            if (p.Value.GetProperty("type").GetString() != "Selector") continue;
            string current = p.Value.GetProperty("now").GetString() ?? "";
            var nodes = p.Value.GetProperty("all").EnumerateArray().Select(x => x.GetString()!)
                .Where(n => Usable(n) || n == current)
                .Select(n => new Node(n, Display(n), Delay(n), n == current)).ToArray();
            groups.Add(new Group(p.Name, current, nodes));
        }
        return new Snapshot(mode, groups.ToArray());
    }

    public async Task<Snapshot> Select(string group, string node, CancellationToken token)
    {
        using var response = await http.PutAsJsonAsync("proxies/" + Uri.EscapeDataString(group), new { name = node }, token);
        response.EnsureSuccessStatusCode();
        var result = await Read(token);
        if (!result.Groups.Any(g => g.Name == group && g.Now == node)) throw new IOException("切换未生效");
        return result;
    }

    public async Task<Snapshot> ChangeMode(string mode, CancellationToken token)
    {
        using var response = await http.PatchAsJsonAsync("configs", new { mode }, token);
        response.EnsureSuccessStatusCode();
        var result = await Read(token);
        if (result.Mode != mode) throw new IOException("模式未生效");
        return result;
    }

    public void Dispose() => http.Dispose();
}
