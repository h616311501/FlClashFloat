using FlClashFloat;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

var config = new { patchClashConfig = new Dictionary<string, string>
    { ["external-controller"] = "localhost:17890", ["secret"] = "test" } };
var prefs = new Dictionary<string, string> { ["flutter.config"] = JsonSerializer.Serialize(config) };
var parsed = Connection.FromPreferences(JsonSerializer.SerializeToUtf8Bytes(prefs));
Assert(parsed.Port == 17890 && parsed.Authorization().ToString() == "Bearer test");
Assert(Connection.FromPreferences(JsonSerializer.SerializeToUtf8Bytes(config)).Port == 17890);
foreach (var address in new[] { "", "10.0.0.1:9090", "0.0.0.0:9090", "https://example.invalid", "localhost:0" })
{
    config.patchClashConfig["external-controller"] = address;
    try
    {
        Connection.FromPreferences(JsonSerializer.SerializeToUtf8Bytes(config));
        throw new Exception("Invalid controller accepted");
    }
    catch (InvalidDataException) { }
}
var basic = new Connection { Method = Login.Basic, User = "test", Password = "demo" };
Assert(basic.Authorization().ToString() == "Basic dGVzdDpkZW1v");
var chain = new Snapshot("global", [new("unused", "A", []), new("GLOBAL", "main", []), new("main", "B", [])]);
Assert(chain.Choices.Select(g => g.Name).SequenceEqual(["GLOBAL", "main"]));
Assert(chain.Pick("unused")?.Name == "GLOBAL");
Assert((chain with { Mode = "rule" }).Pick("main")?.Now == "B");
Assert((chain with { Mode = "direct" }).Choices.Length == 0);
var fake = new Fake();
using var api = new Controller(fake, parsed);
var start = await api.Read(default);
Assert(start.Primary is { Name: "GLOBAL", Now: "A", Nodes.Length: 2 });
Assert((await api.Select("GLOBAL", "B", default)).Primary?.Now == "B");
Assert((await api.ChangeMode("rule", default)).Primary?.Name == "节点 / +");
Assert((await api.Select("节点 / +", "B", default)).Primary?.Now == "B");
Assert((await api.ChangeMode("direct", default)).Mode == "direct");
Assert((await api.ChangeMode("global", default)).Primary?.Now == "B");
fake.DelaySelection = true;
Assert((await api.Select("GLOBAL", "A", default)).Primary?.Now == "A");
fake.DelaySelection = false;
fake.Ignore = true;
try
{
    await api.Select("GLOBAL", "B", default);
    throw new Exception("Unconfirmed selection accepted");
}
catch (InvalidDataException) { }
fake.Reject = true;
try
{
    await api.Select("GLOBAL", "B", default);
    throw new Exception("Denied write not detected");
}
catch (HttpRequestException ex) { Assert(Controller.Explain(ex).Contains("403")); }
var rates = new List<(long,long)>();
try { await api.Traffic((up, down) => rates.Add((up, down)), default); }
catch (EndOfStreamException) { }
Assert(rates.SequenceEqual([(104L, 250L), (0L, 0L)]));
fake.Ignore = fake.Reject = false;
fake.EnablePools();
var split = await api.ChangeMode("rule", default);
Assert(split.ResolveNode(split.Route(1)!)?.Name == "B");
Assert(split.Route(0)!.Nodes.Length == 3);
var cute = split.Route(0)!.Nodes.Single(n => n.Source == "cute");
var nano = split.Route(1)!.Nodes.Single(n => n.Source == "nano");
Assert(cute.ShortLabel == nano.ShortLabel && cute.Name != nano.Name && cute.Delay == "61 ms");
Assert(await api.Delay(cute.Name, default) == 64 && await api.Delay("A", default) == 80);
split = await api.Select("Google专用", cute.Name, default);
Assert(split.Route(0)?.Now == cute.Name && split.Route(1)?.Now == "顶级机场");
split = await api.Select("普通代理", nano.Name, default);
Assert(split.Route(0)?.Now == cute.Name && split.Route(1)?.Now == nano.Name);
Assert(split.HasSplitRoutes && !start.HasSplitRoutes);
var renamed = split with { Groups = split.Groups.Select(g => g.Name switch {
    "Google专用" => g with { Name = "Google 节点" },
    "普通代理" => g with { Name = "普通节点" },
    _ => g }).ToArray() };
Assert(renamed.HasSplitRoutes && renamed.Route(0)?.Now == cute.Name && renamed.Route(1)?.Now == nano.Name);
Assert(!(renamed with { Mode = "global" }).HasSplitRoutes);
Assert(split.RouteNodes(1, "").All(n => n.Name != "顶级机场"));
Assert(split.RouteNodes(0, "nano").Select(n => n.Name).SequenceEqual([cute.Name, nano.Name]));
Assert(cute.RouteLabel != nano.RouteLabel);
split = await api.SelectRoute(0, "A", default);
Assert(split.Route(0)?.Now == "A" && split.Route(1)?.Now == nano.Name);
split = await api.SelectRoute(1, cute.Name, default);
Assert(split.Route(0)?.Now == "A" && split.Route(1)?.Now == cute.Name);
foreach (var mode in new[] { "global", "direct" })
{
    var other = await api.ChangeMode(mode, default);
    Assert(!other.HasSplitRoutes && other.RouteNodes(1, "").Length == 0);
    try
    {
        await api.SelectRoute(1, nano.Name, default);
        throw new Exception("Inactive route accepted");
    }
    catch (InvalidDataException) { }
}
Assert((await api.ChangeMode("rule", default)).Route(1)?.Now == cute.Name);
Console.WriteLine("PASS: direct node lists, source filtering, independent writes and inactive mode guard");
Console.WriteLine("PASS: independent routes, nested selector, same-name nodes, provider history and delay paths");
Console.WriteLine("PASS: config, auth, active groups, traffic, filtering, group encoding, switching, delayed readback, rejected writes");

static void Assert(bool condition)
{
    if (!condition) throw new Exception("Assertion failed");
}

sealed class Fake : HttpMessageHandler
{
    string mode = "global";
    readonly Dictionary<string,string> selected = new() { ["GLOBAL"] = "A", ["节点 / +"] = "A" };
    public bool Ignore, Reject, DelaySelection;
    string? delayed;
    const string Cute = "[配置池-cute] 日本 / A+";
    const string Nano = "[配置池-nanoPort] 日本 / A+";
    public void EnablePools()
    {
        selected["顶级机场"] = "B";
        selected["普通代理"] = "顶级机场";
        selected["Google专用"] = "A";
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Headers.Authorization?.ToString() != "Bearer test") throw new Exception("Missing token");
        string path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get)
        {
            HttpContent result = path switch {
                "/traffic" => new StringContent("{\"up\":104,\"down\":250}\n{\"up\":0,\"down\":0}\n"),
                "/configs" => JsonContent.Create(new { mode }),
                "/proxies" => JsonContent.Create(new { proxies = selected.ToDictionary(x => x.Key,
                    x => new { type = "Selector", now = x.Value, all = x.Key switch {
                        "普通代理" => new[] { "顶级机场", "A", Cute, Nano },
                        "Google专用" => new[] { "A", Cute, Nano, "[配置池-cute] 剩余流量：1 GB", "[配置池-nanoPort] 官网" },
                        _ => new[] { "A", "B", "REJECT", "剩余流量：1 GB" }
                    } }) }),
                "/providers/proxies" => JsonContent.Create(new { providers = new Dictionary<string,object> {
                    ["配置池-cute"] = new { proxies = new[] { new { name = Cute, history = new[] { new { delay = 61 } } } } }
                }}),
                "/proxies/A/delay" => JsonContent.Create(new { delay = 80 }),
                _ when path == $"/providers/proxies/{Uri.EscapeDataString("配置池-cute")}/{Uri.EscapeDataString(Cute)}/healthcheck"
                    => JsonContent.Create(new { delay = 64 }),
                _ => throw new Exception(path)
            };
            if (path == "/proxies" && delayed != null)
            {
                selected["GLOBAL"] = delayed;
                delayed = null;
            }
            return new HttpResponseMessage { Content = result };
        }
        if (Reject) return new HttpResponseMessage(HttpStatusCode.Forbidden);
        var data = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
        if (request.Method == HttpMethod.Patch && path == "/configs") mode = data.GetProperty("mode").GetString()!;
        else if (request.Method == HttpMethod.Put && path.StartsWith("/proxies/"))
        {
            var key = selected.Keys.Single(k => "/proxies/" + Uri.EscapeDataString(k) == path);
            if (DelaySelection) delayed = data.GetProperty("name").GetString()!;
            else if (!Ignore) selected[key] = data.GetProperty("name").GetString()!;
        }
        else throw new Exception(path);
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }
}
