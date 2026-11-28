using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Tests;

/// <summary>Empty shop, brand-new account: every read route answers without a server error. Same as the Python test_empty_states.</summary>
public class EmptyStatesTests(ApiFactory f) : ApiTest(f)
{
    private static readonly string[] Skip = ["webhook", "/api/auth/", "download", "export"];

    private async Task<(int Sent, List<string> Bad)> Bare(Api who, bool admin)
    {
        var routes = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET"))
            .Select(e => "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'))
            .Where(p => p.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && p.Contains("/admin", StringComparison.OrdinalIgnoreCase) == admin && !Skip.Any(s => p.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .Distinct().ToList();
        int sent = 0; var bad = new List<string>();
        foreach (var path in routes)
        {
            var url = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", "00000000-0000-0000-0000-000000000000");
            try
            {
                var r = await who.B.Get(url, who.Token);
                sent++;
                if (r.Status >= 500) bad.Add($"GET {path} {r.Status}");
            }
            catch (Exception e) { bad.Add($"GET {path} EXC {e.GetType().Name}"); }
        }
        return (sent, bad);
    }

    [Fact]
    public async Task Staff_read_routes_on_an_empty_shop()
    {
        var (sent, bad) = await Bare(await Admin(), true);
        Assert.True(sent > 90, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Take(40)));
    }

    [Fact]
    public async Task Customer_read_routes_for_a_brand_new_account()
    {
        var (sent, bad) = await Bare(await LoginPhone("9880000127", "Brand New"), false);
        Assert.True(sent > 90, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Take(40)));
    }
}
