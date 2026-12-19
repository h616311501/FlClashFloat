using FlClashFloat;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

var fake = new Fake();
using var api = new Controller(fake, 9090, "test");
var start = await api.Read(default);
Assert(start.Primary is { Name: "GLOBAL", Now: "A", Nodes.Length: 2 });
Assert((await api.Select("GLOBAL", "B", default)).Primary?.Now == "B");
Assert((await api.ChangeMode("rule", default)).Primary?.Name == "节点 / +");
Assert((await api.Select("节点 / +", "B", default)).Primary?.Now == "B");
Assert((await api.ChangeMode("direct", default)).Mode == "direct");
Assert((await api.ChangeMode("global", default)).Primary?.Now == "B");
fake.Ignore = true;
try
{
    await api.Select("GLOBAL", "A", default);
    throw new Exception("Unconfirmed selection accepted");
}
catch (IOException) { }
var rates = new List<(long,long)>();
try { await api.Traffic((up, down) => rates.Add((up, down)), default); }
catch (EndOfStreamException) { }
Assert(rates.SequenceEqual([(104L, 250L), (0L, 0L)]));
Console.WriteLine("PASS: traffic, EOF, filtering, group encoding, node change, modes, confirmation");

static void Assert(bool condition)
{
    if (!condition) throw new Exception("Assertion failed");
}

sealed class Fake : HttpMessageHandler
{
    string mode = "global";
    readonly Dictionary<string,string> selected = new() { ["GLOBAL"] = "A", ["节点 / +"] = "A" };
    public bool Ignore;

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
            return new HttpResponseMessage { Content = result };
        }
        var data = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
        if (request.Method == HttpMethod.Patch && path == "/configs") mode = data.GetProperty("mode").GetString()!;
        else if (request.Method == HttpMethod.Put && path.StartsWith("/proxies/"))
        {
            var key = selected.Keys.Single(k => "/proxies/" + Uri.EscapeDataString(k) == path);
            if (!Ignore) selected[key] = data.GetProperty("name").GetString()!;
        }
        else throw new Exception(path);
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }
}
