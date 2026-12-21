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
                    x => new { type = "Selector", now = x.Value, all = new[] { "A", "B", "REJECT", "剩余流量：1 GB" } }) }),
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
