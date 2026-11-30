using System.Reflection;
using System.Text.Json.Nodes;
namespace Tests;
/// <summary>Input-validation sweep: every POST/PUT/PATCH route that takes a JSON body gets oversize, unicode, negative and wrong-type values
/// in each body field, as admin, as a seller and as a shopper. Any 2xx/3xx/4xx is fine; a 5xx or an exception is a bug.</summary>
public class InputFuzzTests(ApiFactory f) : ApiTest(f)
{
    private static readonly string[] Skip = ["/logout", "/webhook", "/upload", "/import", "/images", "/videos", "/documents", "/photo", "/app", "/files", "/media", "/restore", "/backup"];
    private static readonly string[] BadStrings = [new string('x', 20000), "\u0000", string.Concat(Enumerable.Repeat("😀", 300)), "\u202eabc", "-1", new string('9', 40), "' OR 1=1 --", "<script>alert(1)</script>"];
    private static readonly double[] BadNums = [-1, 0, 9.3e18, 1e30, -9.3e18, 1.5e308];

    private static JsonNode? Sample(System.Text.Json.JsonElement o)
    {
        if (o.ValueKind != System.Text.Json.JsonValueKind.Object) return "abc";
        if (o.TryGetProperty("enum", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.Array && e.GetArrayLength() > 0) return JsonNode.Parse(e[0].GetRawText());
        var t = o.TryGetProperty("type", out var tt) && tt.ValueKind == System.Text.Json.JsonValueKind.String ? tt.GetString() : null;
        if (t == "object" || o.TryGetProperty("properties", out _))
        {
            var r = new JsonObject();
            if (o.TryGetProperty("properties", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Object) foreach (var kv in p.EnumerateObject()) r[kv.Name] = Sample(kv.Value);   // later duplicates overwrite
            return r;
        }
        if (t == "array") return o.TryGetProperty("items", out var it) ? new JsonArray(Sample(it)) : new JsonArray();
        if (t == "integer") return (long)Math.Max(1, o.TryGetProperty("minimum", out var mn) && mn.ValueKind == System.Text.Json.JsonValueKind.Number ? mn.GetDouble() : 1);
        if (t == "number") return 1.0;
        if (t == "boolean") return true;
        return o.TryGetProperty("format", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.String && f.GetString() == "uuid" ? Guid.NewGuid().ToString() : "abc";
    }

    private static IEnumerable<(string Field, JsonNode Body)> Mutations(JsonObject b)
    {
        foreach (var (k, v) in b.ToList())
        {
            var vals = new List<JsonNode?> { null, new JsonArray(), new JsonObject(), true, "abc", new JsonArray(1, 2), new JsonObject { ["a"] = 1 } };
            if (v is JsonValue jv && jv.TryGetValue<string>(out _)) vals.AddRange(BadStrings.Select(x => (JsonNode?)x));
            else if (v is JsonValue jn && !jn.TryGetValue<bool>(out _)) vals.AddRange(BadNums.Select(x => (JsonNode?)x));
            foreach (var bad in vals)
            {
                var m = (JsonObject)b.DeepClone();
                m[k] = bad?.DeepClone();
                yield return (k, m);
            }
        }
    }

    [Fact]
    public async Task No_post_put_patch_route_answers_with_a_server_error()
    {
        var admin = await Admin();
        var (_, _, _) = await CheckoutRulesTests.ShirtInStock("9400000970", "fuzz-shirt");
        var seller = await LoginPhone("9400000970", "Fuzz Seller");
        var buyer = await LoginPhone("9760000001", "Fuzz Buyer");
        using var stream = Assembly.Load("API").GetManifestResourceStream("API.Infrastructure.body-rules.json")!;
        using var doc = System.Text.Json.JsonDocument.Parse(stream);
        var bad = new SortedSet<string>();
        var seen = new Dictionary<int, int>();
        var n = 0;
        foreach (var entry in doc.RootElement.EnumerateObject())
        {
            var key = entry.Name;
            var sp = key.IndexOf(' ');
            var method = key[..sp];
            var path = key[(sp + 1)..];
            if (Skip.Any(path.Contains) || !entry.Value.TryGetProperty("schema", out var schema)) continue;
            var url = path.Replace("{}", Guid.NewGuid().ToString());
            var who = path.StartsWith("/api/admin") ? admin : path.StartsWith("/api/seller") ? seller : buyer;
            if (Sample(schema) is not JsonObject baseBody) continue;
            var cases = new List<(string, JsonNode)> { ("base", baseBody) };
            cases.AddRange(Mutations(baseBody));
            foreach (var (field, payload) in cases)
            {
                n++;
                try
                {
                    var r = method switch { "PUT" => await who.Put(url, payload), "PATCH" => await who.Patch(url, payload), _ => await who.Post(url, payload) };
                    seen[r.Status / 100] = seen.GetValueOrDefault(r.Status / 100) + 1;
                    if (r.Status >= 500) bad.Add($"{method} {path} {field} -> {r.Status}");
                }
                catch (Exception ex) { bad.Add($"{method} {path} {field} -> EXC {ex.GetType().Name}: {ex.Message[..Math.Min(80, ex.Message.Length)]}"); }
            }
        }
        Console.WriteLine($"cases {n} by class {string.Join(",", seen.Select(x => $"{x.Key}xx={x.Value}"))}");
        Assert.True(seen.GetValueOrDefault(4) > 1000, "the sweep must reach validation");
        Assert.True(bad.Count == 0, $"{bad.Count} server errors:\n" + string.Join("\n", bad.Take(60)));
    }
}
