using Utils;
using BAL;
using BAL.Interface;
using DAL;
using Utils.Interface;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Tests;

/// <summary>Odd bodies (empty, huge text, NUL characters, wrong types, absurd numbers) never end as a server error on any
/// staff or customer route. Same sweep as the Python version's test_odd_bodies.</summary>
public class OddBodiesTests(ApiFactory f) : ApiTest(f)
{
    private static readonly string[] Skip = ["logout", "backup", "restore", "purge", "import", "webhook", "/api/auth/"];

    private static readonly object[] Bodies =
    [
        new { },
        new { name = new string('x', 100_000), title = "a\u0000b", value = "z", code = "\u0000\u0000", reason = new string('r', 50_000) },
        new object[] { },
        new { id = (string?)null, value = (string?)null, enabled = "maybe", amount_paise = -100_000_000_000_000_000L },
    ];

    private async Task<(int Sent, List<string> Bad)> Sweep(Api who, bool admin, string? prefix = null, object[]? bodies = null)
    {
        var routes = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Where(m => m is "POST" or "PUT" or "PATCH").Select(m => (Method: m, Path: "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'))))
            .Where(r => r.Path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && (prefix != null ? r.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) : r.Path.Contains("/admin", StringComparison.OrdinalIgnoreCase) == admin) && !Skip.Any(s => r.Path.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .Distinct().ToList();
        int sent = 0; var bad = new List<string>();
        foreach (var (method, path) in routes)
        {
            var url = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", "00000000-0000-0000-0000-000000000000");
            foreach (var body in bodies ?? Bodies)
            {
                try
                {
                    var r = await who.B.SendAsync(new HttpMethod(method), url, body, who.Token);
                    sent++;
                    if (r.Status >= 500) bad.Add($"{method} {path} {r.Status}");
                }
                catch (Exception e) { bad.Add($"{method} {path} EXC {e.GetType().Name}"); }
            }
        }
        return (sent, bad);
    }

    [Fact]
    public async Task Staff_routes_never_server_error_on_odd_bodies()
    {
        var (sent, bad) = await Sweep(await Admin(), true);
        Assert.True(sent > 300, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Take(30)));
    }

    [Fact]
    public async Task Customer_routes_never_server_error_on_odd_bodies()
    {
        var (sent, bad) = await Sweep(await LoginPhone("9880000124", "Fuzz Customer"), false);
        Assert.True(sent > 300, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Take(30)));
    }

    [Fact]
    public async Task Seller_routes_never_server_error_on_odd_bodies()
    {
        await CheckoutRulesTests.ShirtInStock("9400000791", "fuzz-seller");
        var (sent, bad) = await Sweep(await LoginPhone("9400000791", "Fuzz Seller"), false, "/api/seller");
        Assert.True(sent > 100, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Take(30)));
    }

    [Fact]
    public async Task Upload_routes_never_server_error_on_empty_garbage_or_oversized_files_for_staff_and_sellers()
    {
        await CheckoutRulesTests.ShirtInStock("9400000793", "fuzz-upload");
        var routes = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()?.Parameters.Any(p => p.ParameterType == typeof(IFormFile) || p.ParameterType.GetProperties().Any(x => x.PropertyType == typeof(IFormFile))) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Where(m => m is "POST" or "PUT" or "PATCH").Select(m => (Method: m, Path: "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'))))
            .Where(r => !r.Path.Contains("backup", StringComparison.OrdinalIgnoreCase) && !r.Path.Contains("restore", StringComparison.OrdinalIgnoreCase))
            .Distinct().ToList();
        var seller = await LoginPhone("9400000793", "Upload Seller");
        var bad = new List<string>(); int sent = 0;
        foreach (var who in new[] { await Admin(), seller })
            foreach (var (method, path) in routes)
            {
                var url = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", "00000000-0000-0000-0000-000000000000");
                var junk = new byte[2048];
                new Random(7).NextBytes(junk);
                foreach (var (bytes, type, name) in new (byte[], string, string)[] { ([], "image/png", "a.png"), (junk, "image/png", "a.png"), (junk, "application/pdf", "../../a.pdf"), (junk, "text/csv", "a.csv"), (new byte[3_000_000], "application/octet-stream", "big.bin") })
                {
                    using var form = new MultipartFormDataContent();
                    var part = new ByteArrayContent(bytes); part.Headers.ContentType = new(type);
                    form.Add(part, "file", name); form.Add(new StringContent("x"), "kind");
                    try
                    {
                        var r = await who.B.SendAsync(new HttpMethod(method), url, form, who.Token); sent++;
                        if (r.Status >= 500) bad.Add($"{method} {path} {r.Status} {name}");
                    }
                    catch (Exception e) { bad.Add($"{method} {path} EXC {e.GetType().Name}"); }
                }
            }
        Assert.True(sent > 50, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Distinct().Take(30)));
    }

    [Fact]
    public async Task Odd_path_ids_and_broken_bodies_never_server_error_for_staff_customers_and_sellers()
    {
        await CheckoutRulesTests.ShirtInStock("9400000794", "fuzz-paths");
        var routes = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Path: "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'))))
            .Where(r => r.Path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && !Skip.Any(x => r.Path.Contains(x, StringComparison.OrdinalIgnoreCase)) && !r.Path.Contains("download", StringComparison.OrdinalIgnoreCase) && !r.Path.Contains("export", StringComparison.OrdinalIgnoreCase))
            .Distinct().ToList();
        var bad = new List<string>(); int sent = 0;
        var contents = new (string Body, string Type)[] { ("{bad json", "application/json"), ("just text", "text/plain"), (new string('[', 20000), "application/json"), (string.Concat(Enumerable.Repeat("{\"a\":", 5000)), "application/json") };
        foreach (var who in new[] { await Admin(), await LoginPhone("9400000794", "Path Seller"), await LoginPhone("9880000795", "Path Customer") })
            foreach (var (method, path) in routes)
            {
                foreach (var id in new[] { "not-a-uuid", new string('9', 400), "..%2f..%2fetc" })
                {
                    if (!path.Contains('{')) break;
                    var url = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", id);
                    try { var r = await who.B.SendAsync(new HttpMethod(method), url, method is "GET" or "DELETE" ? null : new { }, who.Token); sent++; if (r.Status >= 500) bad.Add($"{method} {path} {r.Status} id={id[..Math.Min(8, id.Length)]}"); }
                    catch (Exception e) { bad.Add($"{method} {path} EXC {e.GetType().Name} {e.Message[..Math.Min(60, e.Message.Length)]} id={id[..Math.Min(8, id.Length)]}"); }
                }
                if (method is not ("POST" or "PUT" or "PATCH")) continue;
                var zero = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", "00000000-0000-0000-0000-000000000000");
                foreach (var (body, type) in contents)
                {
                    using var content = new StringContent(body, System.Text.Encoding.UTF8, new System.Net.Http.Headers.MediaTypeHeaderValue(type));
                    try { var r = await who.B.SendAsync(new HttpMethod(method), zero, content, who.Token); sent++; if (r.Status >= 500) bad.Add($"{method} {path} {r.Status} {type} {body[..4]}"); }
                    catch (Exception e) { bad.Add($"{method} {path} EXC {e.GetType().Name}"); }
                }
            }
        Assert.True(sent > 500, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Distinct().Take(30)));
    }

    private static readonly string Fancy = "😀👩‍👩‍👧 \u202Eevil\u202C مرحبا 你好 தமிழ் \U0001F9D1\u200D\U0001F4BB \u0301\u0301";
    private static readonly object[] UnicodeBodies =
    [
        new { name = Fancy, title = Fancy, label = Fancy, comment = Fancy, text = Fancy, note = Fancy, reason = Fancy, message = Fancy, description = Fancy, code = Fancy, query = Fancy, q = Fancy, line1 = Fancy, city = Fancy, display_name = Fancy, subject = Fancy, body = Fancy },
        new { name = string.Concat(Enumerable.Repeat("😀", 5000)), title = string.Concat(Enumerable.Repeat("\u202E", 3000)), text = string.Concat(Enumerable.Repeat("a\u0301", 20000)), note = "\uD800 lone surrogate", reason = "\uFFFF\uFFFE" },
    ];

    [Fact]
    public async Task Emoji_right_to_left_and_odd_unicode_text_never_server_error_on_any_write_route()
    {
        await CheckoutRulesTests.ShirtInStock("9400000795", "fuzz-unicode");
        int total = 0; var bad = new List<string>();
        foreach (var (who, admin, prefix) in new (Api, bool, string?)[] { (await Admin(), true, null), (await LoginPhone("9400000795", "Unicode Seller"), false, "/api/seller"), (await LoginPhone("9880000796", "Unicode Customer"), false, null) })
        {
            var (sent, b) = await Sweep(who, admin, prefix, UnicodeBodies);
            total += sent; bad.AddRange(b);
        }
        Assert.True(total > 500, $"only {total} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Distinct().Take(30)));
    }

    [Fact]
    public async Task Emoji_and_other_scripts_are_saved_and_read_back_unchanged()
    {
        var text = "Priya 😀 தமிழ் 你好 مرحبا 👩‍👩‍👧";
        var u = await LoginPhone("9880000797", "Round Trip");
        var add = await u.Post("/api/addresses", new { full_name = text, phone = "9876500000", line1 = "4 Lake View St 🏠", city = "Chennai", state_code = "33", pincode = "600028" });
        Assert.True(add.Status == 201, add.ToString());
        var got = (await u.Get("/api/addresses")).Json;
        var first = (got is JsonArray ? got : got["items"])![0]!;
        Assert.Equal(text, first["full_name"]!.GetValue<string>());
        Assert.Equal("4 Lake View St 🏠", first["line1"]!.GetValue<string>());
        var t = await u.Post("/api/support/tickets", new { category = "order", subject = "Need help 🙏", message = text });
        Assert.True(t.Status == 201, t.ToString());
        var back = (await u.Get($"/api/support/tickets/{t.Json["id"]!.GetValue<string>()}")).Json;
        static IEnumerable<string> Strings(JsonNode? n) => n switch { JsonValue v when v.TryGetValue<string>(out var x) => [x], JsonObject o => o.SelectMany(kv => Strings(kv.Value)), JsonArray arr => arr.SelectMany(Strings), _ => [] };
        Assert.Contains(text, Strings(back));
        Assert.Contains("Need help 🙏", Strings(back));
    }

    [Fact]
    public async Task Odd_request_headers_never_server_error()
    {
        var headers = new (string, string)[]
        {
            ("Authorization", "Bearer " + new string('a', 9000)), ("Authorization", "Bearer a.b.c"), ("Authorization", "Bearer "), ("Authorization", "Basic !!!"),
            ("Authorization", "Bearer eyJhbGciOiJub25lIn0.eyJzdWIiOiIxIn0."), ("Cookie", "x=" + new string('y', 7000)), ("Cookie", "a=b; ; =; =="),
            ("Accept-Language", "xx-ZZ;q=abc,*;q=9," + string.Concat(Enumerable.Repeat("en,", 2000))), ("X-Forwarded-For", new string('a', 5000)),
            ("X-Forwarded-For", "::1,,,  ,999.999.999.999"), ("X-Real-IP", "not an ip"), ("Accept", "*/*;q=x, application/json;q=-1"), ("User-Agent", "u"), ("User-Agent", new string('u', 5000)),
            ("Origin", "null"), ("Referer", "http://[::1"),
        };
        var paths = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET"))
            .Select(e => "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'))
            .Where(p => p.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && !Skip.Any(x => p.Contains(x, StringComparison.OrdinalIgnoreCase)) && !p.Contains("/admin", StringComparison.OrdinalIgnoreCase) && !p.Contains("download", StringComparison.OrdinalIgnoreCase) && !p.Contains("export", StringComparison.OrdinalIgnoreCase))
            .Select(p => System.Text.RegularExpressions.Regex.Replace(p, @"\{[^}]+\}", "00000000-0000-0000-0000-000000000000")).Distinct().Take(60).Concat(["/api/auth/me", "/api/site", "/api/cart"]).ToList();
        var bad = new List<string>(); int sent = 0;
        var browser = Factory.Browser();
        foreach (var (k, v) in headers)
            foreach (var p in paths)
            {
                try
                {
                    var r = await browser.SendAsync(HttpMethod.Get, p, null, null, new Dictionary<string, string> { [k] = v }); sent++;
                    if (r.Status >= 500) bad.Add($"{p} {k} {r.Status}");
                }
                catch (Exception e) { bad.Add($"{p} {k} EXC {e.GetType().Name} {e.Message[..Math.Min(50, e.Message.Length)]}"); }
            }
        Assert.True(sent > 500, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Distinct().Take(20)));
    }

    [Fact]
    public async Task Parallel_default_address_switches_leave_exactly_one_default()
    {
        var u = await LoginPhone("9880000799", "Default Racer");
        var ids = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var r = await u.Post("/api/addresses", new { full_name = "Priya S", phone = "9876500000", line1 = $"{i + 1} Lake View St", city = "Chennai", state_code = "33", pincode = "600028", is_default = false });
            Assert.True(r.Status == 201, r.ToString());
            ids.Add(r.Json["id"]!.GetValue<string>());
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(n => u.Put($"/api/addresses/{ids[n % 4]}", new { full_name = "Priya S", phone = "9876500000", line1 = $"{n % 4 + 1} Lake View St", city = "Chennai", state_code = "33", pincode = "600028", is_default = true })));
        Assert.All(results, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM addresses WHERE user_id = @id AND is_default = 1", new { id = u.Id }));
    }

    [Fact]
    public async Task Duplicate_wishlist_adds_at_once_leave_one_entry_and_no_server_error()
    {
        var (_, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000796", "fuzz-wish");
        var u = await LoginPhone("9880000800", "Wish Racer");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => u.Put($"/api/wishlist/{productId}")));
        Assert.All(results, x => Assert.True(x.Status == 200 || x.Status == 404, x.ToString()));
        Assert.Contains(results, x => x.Status == 200);
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM wishlist_items WHERE user_id = @id", new { id = u.Id }));
    }

    [Fact]
    public async Task The_same_cart_add_and_stock_alert_at_once_never_give_a_server_error()
    {
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000797", "fuzz-cart-race");
        var u = await LoginPhone("9880000801", "Cart Racer");
        var adds = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => u.Post("/api/cart/items", new { variant_id = variantId, qty = 1 })));
        Assert.All(adds, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM cart_items WHERE user_id = @id", new { id = u.Id }));
        var alerts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => u.Post("/api/alerts/stock", new { variant_id = variantId })));
        Assert.All(alerts, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.True(await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM stock_alerts WHERE user_id = @id", new { id = u.Id }) <= 1);
    }

    [Fact]
    public async Task Address_fields_at_their_exact_maximum_are_saved_and_one_over_is_refused()
    {
        var u = await LoginPhone("9880000802", "Max Length");
        var e = "\U0001F600";
        string Rep(int n) => string.Concat(Enumerable.Repeat(e, n));
        var ok = new Dictionary<string, object>
        {
            ["full_name"] = Rep(120), ["phone"] = "9876500000", ["line1"] = Rep(200), ["line2"] = Rep(200), ["landmark"] = Rep(120),
            ["city"] = Rep(80), ["state_code"] = "33", ["pincode"] = "600028", ["label"] = Rep(40), ["instructions"] = Rep(300),
        };
        var r = await u.Post("/api/addresses", ok);
        Assert.True(r.Status == 201, r.ToString());
        foreach (var (field, n) in new[] { ("full_name", 121), ("line1", 201), ("line2", 201), ("landmark", 121), ("city", 81), ("label", 41), ("instructions", 301) })
        {
            var bad = new Dictionary<string, object>(ok) { [field] = new string('a', n) };
            var x = await u.Post("/api/addresses", bad);
            Assert.True(x.Status == 422 || x.Status == 400, field + " " + x.ToString());
        }
    }

    [Fact]
    public async Task Review_at_exact_maximum_with_emoji_is_saved_and_parallel_saves_never_give_a_server_error()
    {
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000798", "fuzz-review-max");
        var u = await LoginPhone("9880000803", "Review Max");
        var addr = await AddAddress(u, state: "33");
        await u.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await u.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'delivered', delivered_at = UTC_TIMESTAMP(6) WHERE id = @sid", new { sid });
        var path = "/api/catalog/products/fuzz-review-max/reviews";
        var e = "\U0001F600";
        var title = string.Concat(Enumerable.Repeat(e, 120));
        var body = string.Concat(Enumerable.Repeat(e, 4000));
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => u.Put(path, new { rating = 5, title, body })));
        Assert.All(results, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.True(results.Any(x => x.Status is 200 or 201), results[0].ToString());
        var over = await u.Put(path, new { rating = 5, title, body = body + "a" });
        Assert.Equal(422, over.Status);
        Assert.True(await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM reviews WHERE user_id = @id", new { id = u.Id }) <= 1);
    }

    [Fact]
    public async Task The_same_push_token_registered_at_once_by_two_people_never_gives_a_server_error()
    {
        var a = await LoginPhone("9880000804", "Push A");
        var b = await LoginPhone("9880000805", "Push B");
        var token = new string('t', 40);
        var calls = Enumerable.Range(0, 6).Select(i => (i % 2 == 0 ? a : b).Post("/api/push/tokens", new { token, platform = "android", app = "shop" }));
        var results = await Task.WhenAll(calls);
        Assert.All(results, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM push_tokens WHERE token = @token", new { token }));
    }

    [Fact]
    public async Task The_same_referral_code_applied_at_once_counts_once_and_never_gives_a_server_error()
    {
        var admin = await Admin();
        var ann = await LoginPhone("9880000806", "Ref Ann");
        var bob = await LoginPhone("9880000807", "Ref Bob");
        var code = (await ann.Get("/api/referral")).Json["code"]!.GetValue<string>();
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { referral = new { enabled = true, min_order_paise = 100, referrer_reward_paise = 10000, friend_reward_paise = 5000 } })).Status);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => bob.Post("/api/referral/apply", new { code })));
        Assert.All(results, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, results.Count(x => x.Status == 200));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM referrals WHERE referee_id = @id", new { id = bob.Id }));
    }

    [Fact]
    public async Task Gift_card_redeemed_many_times_at_once_pays_out_once()
    {
        var admin = await Admin();
        var u = await LoginPhone("9880000808", "Gift Racer");
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { gift_cards = new { enabled = true, min_paise = 10000, max_paise = 100000 } })).Status);
        var made = await admin.Post("/api/admin/growth/gift-cards", new { amount_paise = 20000 });
        Assert.True(made.Status is 200 or 201, made.ToString());
        var code = made.Json["items"]![0]!["code"]!.GetValue<string>();
        var rs = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => u.Post("/api/gift-cards/redeem", new { code, amount_paise = 12000 })));
        Assert.All(rs, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, rs.Count(x => x.Status == 200));
        Assert.Equal(12000, await ApiFactory.DbScalarAsync<int>("SELECT COALESCE(SUM(amount_paise),0) FROM gift_card_uses WHERE user_id = @id", new { id = u.Id }));
    }

    [Fact]
    public async Task One_cart_checked_out_many_times_at_once_makes_one_order_and_takes_stock_once()
    {
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000799", "fuzz-double-checkout");
        var before = await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @id", new { id = variantId });
        var u = await LoginPhone("9880000809", "Checkout Racer");
        var addr = await AddAddress(u, state: "33");
        await u.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var rs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => u.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") })));
        Assert.All(rs, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, rs.Count(x => x.Status == 201));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM orders WHERE user_id = @id", new { id = u.Id }));
        Assert.Equal(before - 1, await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @id", new { id = variantId }));
    }

    [Fact]
    public async Task Paying_and_cancelling_at_the_same_moment_never_keeps_money_without_an_order()
    {
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000801", "fuzz-pay-cancel");
        var u = await LoginPhone("9880000810", "Pay Cancel Racer");
        var addr = await AddAddress(u, state: "33");
        await u.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await u.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var oid = Guid.Parse(o.Json["order"]!["id"]!.GetValue<string>());
        var total = o.Json["order"]!["grand_total"]!.GetValue<long>();
        // make it look like an online order still waiting for payment
        await ApiFactory.DbExecAsync("UPDATE orders SET status='pending_payment', payment_method='online', payment_status='pending' WHERE id=@oid", new { oid });
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status='pending_payment' WHERE order_id=@oid", new { oid });
        var pid = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO payments(id,order_id,provider,provider_order_id,amount_paise,currency,status,method,error,created_at) VALUES(@pid,@oid,'razorpay',@rzp,@total,'INR','created','','',UTC_TIMESTAMP())",
            new { pid, oid, rzp = "order_race_" + oid.ToString("N")[..8], total });
        async Task<string> Pay()
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
            var dal = scope.ServiceProvider.GetRequiredService<OrdersDAL>();
            var bal = scope.ServiceProvider.GetRequiredService<IOrdersBAL>();
            try
            {
                await using var uow = await db.BeginAsync();
                var pay = (await dal.LatestPaymentAsync(oid, uow))!;
                var r = await bal.MarkPaidAsync(pay, "pay_race_1", "upi", total, uow);
                await uow.CommitAsync();
                return r;
            }
            catch (Exception e) { return "error:" + e.GetType().Name; }
        }
        var results = await Task.WhenAll(Pay(), u.Post($"/api/orders/{oid}/cancel", new { reason = "Ordered by mistake" }).ContinueWith(t => t.Result.Status.ToString()));
        var subs = await ApiFactory.DbQueryAsync<string>("SELECT status FROM sub_orders WHERE order_id = @oid", new { oid });
        var captured = await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM payments WHERE order_id = @oid AND status = 'captured'", new { oid });
        var refunds = await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount_paise),0) FROM refunds WHERE order_id = @oid", new { oid });
        var note = string.Join(",", results) + " subs=" + string.Join(",", subs) + " captured=" + captured + " refunds=" + refunds;
        Assert.DoesNotContain(results, r => r.StartsWith("error") || r == "500");
        if (captured == 1 && subs.All(x => x == "cancelled")) Assert.True(refunds == total, note);
    }

    [Fact]
    public async Task Delivering_and_cancelling_a_shipped_package_at_once_ends_in_one_state()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000802", "fuzz-deliver-cancel");
        var before = await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @id", new { id = variantId });
        var u = await LoginPhone("9880000811", "Deliver Cancel Racer");
        var addr = await AddAddress(u, state: "33");
        await u.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await u.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var oid = o.Json["order"]!["id"]!.GetValue<string>();
        var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'shipped' WHERE id = @sid", new { sid });
        var rs = await Task.WhenAll(
            admin.Post($"/api/admin/sub-orders/{sid}/deliver", new { }),
            admin.Post($"/api/admin/sub-orders/{sid}/cancel", new { reason = "Returned to origin" }),
            admin.Post($"/api/admin/sub-orders/{sid}/deliver", new { }),
            admin.Post($"/api/admin/sub-orders/{sid}/cancel", new { reason = "Returned to origin" }));
        Assert.All(rs, x => Assert.True(x.Status < 500, x.ToString()));
        var status = await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @sid", new { sid });
        var stock = await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @id", new { id = variantId });
        Assert.True(status is "delivered" or "cancelled", status);
        Assert.Equal(status == "cancelled" ? before : before - 1, stock);
    }

    [Fact]
    public async Task The_same_coupon_code_created_at_once_makes_one_coupon_and_never_a_server_error()
    {
        var admin = await Admin();
        var rs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => admin.Post("/api/admin/coupons", new { code = "RACE50", description = "", kind = "flat", value = 5000, min_order_paise = 0, usage_limit = 10 })));
        Assert.All(rs, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, rs.Count(x => x.Status == 201));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM coupons WHERE code = 'RACE50'"));
    }

    [Fact]
    public async Task Admin_settings_saved_many_times_at_once_never_give_a_server_error()
    {
        var admin = await Admin();
        var calls = new List<Task<Res>>();
        for (var i = 0; i < 4; i++)
        {
            calls.Add(admin.Put("/api/admin/settings", new { admin_layout_default = i % 2 == 0 ? "glass" : "rail" }));
            calls.Add(admin.Put("/api/admin/growth/settings", new { referral = new { enabled = i % 2 == 1, min_order_paise = 100 + i } }));
            calls.Add(admin.Put("/api/admin/review-settings", new { photos = i % 2 == 1 }));
        }
        var rs = await Task.WhenAll(calls);
        Assert.All(rs, x => Assert.True(x.Status < 500, x.ToString()));
    }

    [Fact]
    public async Task An_order_whose_total_is_past_the_32_bit_range_is_placed_or_refused_never_a_server_error()
    {
        var admin = await Admin();
        var set = await admin.Put("/api/admin/settings", new { max_qty_per_item = 10, cod_enabled = true, cod_max_order_paise = 100000000 });
        Assert.True(set.Status == 200, set.ToString());
        var u = await LoginPhone("9880000812", "Big Total");
        var addr = await AddAddress(u, state: "33");
        for (var k = 0; k < 3; k++)
        {
            var (variantId, _, _) = await CheckoutRulesTests.ShirtInStock("940000081" + k, "fuzz-big-total-" + k, "33KOVAI1234K" + k + "Z");
            await ApiFactory.DbExecAsync("UPDATE variants SET price_paise = 100000000, mrp_paise = 100000000, stock = 1000 WHERE id = @id", new { id = variantId });
            var add = await u.Post("/api/cart/items", new { variant_id = variantId, qty = 10 });
            Assert.True(add.Status < 500, add.ToString());
        }
        var cart = await u.Get("/api/cart");
        Assert.True(cart.Status < 500, cart.ToString());
        Assert.True(cart.Json.ToJsonString().Contains("3000000000"), cart.ToString()); // the cart total did not wrap around
        var o = await u.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status < 500, o.ToString());
        if (o.Status == 201)
        {
            var total = o.Json["order"]!["grand_total"]!.GetValue<long>();
            Assert.True(total >= 3_000_000_000L, total.ToString());
            Assert.True((await u.Get($"/api/orders/{o.Json["order"]!["id"]!.GetValue<string>()}")).Status < 500);
        }
    }

    [Fact]
    public async Task Lists_stay_fast_with_thousands_of_rows()
    {
        var admin = await Admin();
        var me = await LoginPhone("9880000820", "Big Data");
        const string digits = "(SELECT 0 d UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9)";
        string Nums(int n) => $"(SELECT a.d + b.d*10 + c.d*100 + e.d*1000 AS n FROM {digits} a, {digits} b, {digits} c, {digits} e) t WHERE t.n < {n}";
        await ApiFactory.DbExecAsync($"INSERT INTO users (phone, email, name, id) SELECT CONCAT('7', LPAD(t.n, 9, '0')), CONCAT('cust', t.n, '@example.test'), CONCAT('Customer ', t.n, ' Kumar'), UUID() FROM {Nums(4000)}");
        await ApiFactory.DbExecAsync($"INSERT INTO audit_logs (action, entity_type, entity_id, detail, created_at, id) SELECT CONCAT('thing.', t.n % 20), 'order', UUID(), REPEAT('x', 80), DATE_SUB(UTC_TIMESTAMP(6), INTERVAL t.n SECOND), UUID() FROM {Nums(6000 > 9999 ? 9999 : 6000)}");
        var slow = new List<string>();
        foreach (var path in new[] { "/api/admin/customers", "/api/admin/customers?q=Customer+39", "/api/admin/customers?kind=customers&page=40", "/api/admin/audit", "/api/admin/audit?page=100", "/api/admin/products", "/api/admin/orders" })
        {
            long best = long.MaxValue;  // the best of up to three tries: a slow query stays slow, a busy machine or a one-off pause does not
            for (var attempt = 0; attempt < 3 && best > 1000; attempt++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var r = await admin.Get(path);
                sw.Stop();
                Assert.True(r.Status == 200, path + " " + r.ToString());
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            Console.WriteLine($"TIMING {path} {best}ms");
            if (best > 1000) slow.Add($"{path} {best}ms");
        }
        Assert.True(slow.Count == 0, string.Join("; ", slow));
    }

    private static async Task Clone(string table, string where, object p, string nums, Dictionary<string, string> over)
    {
        var cols = await ApiFactory.DbQueryAsync<string>("SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = @table AND extra NOT LIKE '%GENERATED%' ORDER BY ordinal_position", new { table });
        var sel = cols.Select(c => c == "id" ? "UUID()" : over.TryGetValue(c, out var v) ? v : "src." + c);
        await ApiFactory.DbExecAsync($"INSERT INTO {table} ({string.Join(",", cols)}) SELECT {string.Join(",", sel)} FROM {table} src, {nums} WHERE {where}", p);
    }

    [Fact]
    public async Task Lists_stay_fast_with_thousands_of_products_and_orders()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000391", "big-shirt");
        var buyer = await LoginPhone("9620000391", "Big Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var oid = Guid.Parse(o.Json["order"]!["id"]!.GetValue<string>());
        const string digits = "(SELECT 0 d UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9)";
        await ApiFactory.DbExecAsync("CREATE TABLE tmp_nums AS SELECT 1 + a.d + b.d*10 + c.d*100 + e.d*1000 AS g FROM " + digits + " a, " + digits + " b, " + digits + " c, " + digits + " e");
        await ApiFactory.DbExecAsync("UPDATE products SET price_from = 100000, mrp_from = 200000, in_stock = 1 WHERE id = @productId", new { productId });
        await Clone("products", "src.id = @productId AND t.g <= 3000", new { productId }, "tmp_nums t", new() { ["slug"] = "CONCAT(src.slug, '-', t.g)", ["title"] = "CONCAT(src.title, ' ', t.g)" });
        await ApiFactory.DbExecAsync("CREATE TABLE tmp_om AS SELECT o.id old_id, UUID() new_id, t.g FROM orders o, tmp_nums t WHERE o.id = @oid AND t.g <= 2000", new { oid });
        var oc = await ApiFactory.DbQueryAsync<string>("SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'orders' AND extra NOT LIKE '%GENERATED%' ORDER BY ordinal_position");
        await ApiFactory.DbExecAsync($"INSERT INTO orders ({string.Join(",", oc)}) SELECT {string.Join(",", oc.Select(c => c == "id" ? "m.new_id" : c == "number" ? "CONCAT(o.number, '-', m.g)" : c == "idempotency_key" ? "CONCAT(LEFT(o.idempotency_key, 20), '-', m.g)" : "o." + c))} FROM orders o JOIN tmp_om m ON m.old_id = o.id");
        var sc = await ApiFactory.DbQueryAsync<string>("SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'sub_orders' AND extra NOT LIKE '%GENERATED%' ORDER BY ordinal_position");
        await ApiFactory.DbExecAsync($"INSERT INTO sub_orders ({string.Join(",", sc)}) SELECT {string.Join(",", sc.Select(c => c == "id" ? "UUID()" : c == "order_id" ? "m.new_id" : c == "number" ? "CONCAT(so.number, '-', m.g)" : "so." + c))} FROM sub_orders so JOIN tmp_om m ON m.old_id = so.order_id");
        var seller = await LoginPhone("9400000391", "Kovai Owner");
        var slow = new List<string>();
        foreach (var (who, path) in new (Api, string)[] { (buyer, "/api/catalog/products"), (buyer, "/api/catalog/products?q=shirt"), (buyer, "/api/catalog/products?q=shirt&sort=price_asc&page=5"), (buyer, "/api/catalog/suggest?q=shi"), (buyer, "/api/catalog/suggest?q=kovai"), (buyer, "/api/catalog/home"), (buyer, "/api/catalog/deals"), (buyer, "/api/catalog/top"), (buyer, "/api/catalog/categories"), (buyer, "/api/catalog/products?category=cat-big-shirt"), (buyer, "/api/catalog/products?in_stock=true&min_rating=3&sort=popular"), (buyer, "/api/catalog/products?q=silk&sort=price_asc&page=30"),
            (admin, "/api/admin/products"), (admin, "/api/admin/products?q=shirt"), (admin, "/api/admin/orders"), (admin, "/api/admin/orders?page=50"), (admin, "/api/admin/returns"), (admin, "/api/admin/refunds"), (admin, "/api/admin/payouts"),
            (seller, "/api/seller/products"), (seller, "/api/seller/orders"), (seller, "/api/seller/orders?page=20"), (seller, "/api/seller/returns"), (seller, "/api/seller/payouts"), (seller, "/api/seller/dashboard"), (buyer, "/api/orders") })
        {
            // the best of up to three tries: a slow query stays slow every time, a busy machine or a one-off pause does not
            long best = long.MaxValue;
            for (var attempt = 0; attempt < 3 && best > 1000; attempt++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var r = await who.Get(path);
                sw.Stop();
                Assert.True(r.Status == 200, path + " " + r.ToString());
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            Console.WriteLine($"TIMING {path} {best}ms");
            if (best > 1000) slow.Add($"{path} {best}ms");
        }
        await ApiFactory.DbExecAsync("DROP TABLE tmp_nums"); await ApiFactory.DbExecAsync("DROP TABLE tmp_om");
        Assert.True(slow.Count == 0, string.Join("; ", slow));
    }

    [Fact]
    public async Task Reviews_stay_fast_with_thousands_on_one_product()
    {
        var admin = await Admin();
        var (_, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000392", "review-shirt");
        await ApiFactory.DbExecAsync("UPDATE products SET price_from = 100000, mrp_from = 200000, in_stock = 1 WHERE id = @productId", new { productId });
        const string digits = "(SELECT 0 d UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9)";
        var nums = $"(SELECT 1 + a.d + b.d*10 + c.d*100 + e.d*1000 AS g FROM {digits} a, {digits} b, {digits} c, {digits} e) t WHERE t.g <= 4000";
        await ApiFactory.DbExecAsync($"INSERT INTO users (id, phone, name, is_admin, is_active, admin_role, totp_enabled, marketing_opt_in, ui_prefs, created_at, updated_at) SELECT UUID(), CONCAT('6', LPAD(t.g, 9, '0')), CONCAT('Reviewer ', t.g), 0, 1, '', 0, 0, CAST('{{}}' AS JSON), UTC_TIMESTAMP(6), UTC_TIMESTAMP(6) FROM {nums}");
        await ApiFactory.DbExecAsync("INSERT INTO reviews (id, product_id, user_id, sub_order_id, verified, rating, title, body, status, media, media_status, seller_reply, helpful_count, report_count, created_at, updated_at) " +
            "SELECT UUID(), @productId, u.id, NULL, 0, 1 + (u.rn % 5), 'Title', REPEAT('good ', 60), IF(u.rn % 10 = 0, 'pending', 'published'), CAST('[]' AS JSON), 'published', '', 0, 0, DATE_SUB(UTC_TIMESTAMP(6), INTERVAL u.rn MINUTE), UTC_TIMESTAMP(6) " +
            "FROM (SELECT id, ROW_NUMBER() OVER (ORDER BY id) rn FROM users WHERE phone LIKE '6%') u", new { productId });
        var slug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @productId", new { productId });
        var seller = await LoginPhone("9400000392", "Kovai Owner");
        var anon = await LoginPhone("9620000392", "Reader");
        var slow = new List<string>();
        foreach (var (who, path) in new (Api, string)[] { (anon, $"/api/catalog/products/{slug}/reviews"), (anon, $"/api/catalog/products/{slug}/reviews?page=100&sort=helpful"), (anon, $"/api/catalog/products/{slug}"),
            (admin, "/api/admin/reviews"), (admin, "/api/admin/reviews?status=pending"), (seller, "/api/seller/reviews") })
        {
            long best = long.MaxValue;  // the best of up to three tries: a slow query stays slow, a busy machine or a one-off pause does not
            for (var attempt = 0; attempt < 3 && best > 1000; attempt++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var r = await who.Get(path);
                sw.Stop();
                Assert.True(r.Status == 200, path + " " + r.ToString());
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            if (best > 1000) slow.Add($"{path} {best}ms");
        }
        Assert.True(slow.Count == 0, string.Join("; ", slow));
    }

    [Fact]
    public async Task Seller_edits_while_shoppers_order_give_no_server_error()
    {
        await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000393", "edit-shirt");
        var seller = await LoginPhone("9400000393", "Kovai Owner");
        var buyers = new List<(Api Who, string Addr)>();
        for (var i = 0; i < 8; i++)
        {
            var b = await LoginPhone($"96200003{i:00}", "Edit Buyer " + i);
            var a = await AddAddress(b, state: "33");
            Assert.Equal(200, (await b.Post("/api/cart/items", new { variant_id = variantId, qty = 2 })).Status);
            buyers.Add((b, a));
        }
        var tasks = new List<Task<Res>>();
        for (var i = 0; i < 6; i++) tasks.Add(seller.Patch($"/api/seller/variants/{variantId}", new { price_paise = 90000 + 100 * i, stock = 12 - i }));
        tasks.Add(seller.Patch($"/api/seller/variants/{variantId}", new { is_active = false }));
        tasks.Add(seller.Patch($"/api/seller/variants/{variantId}", new { is_active = true }));
        tasks.AddRange(buyers.Select(x => x.Who.Post("/api/orders", new { address_id = x.Addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") })));
        var res = await Task.WhenAll(tasks);
        var bad = res.Where(r => r.Status >= 500).Select(r => r.ToString()).ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
        Assert.True(await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }) >= 0);
        _ = productId;
    }

    [Fact]
    public async Task Approve_reject_and_archive_at_once_give_no_server_error()
    {
        var admin = await Admin();
        var (_, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000394", "approve-shirt");
        var seller = await LoginPhone("9400000394", "Kovai Owner");
        await ApiFactory.DbExecAsync("UPDATE products SET status = 'pending', approved_at = NULL WHERE id = @productId", new { productId });
        var res = await Task.WhenAll(
            admin.Post($"/api/admin/products/{productId}/approve"), admin.Post($"/api/admin/products/{productId}/approve"),
            admin.Post($"/api/admin/products/{productId}/reject", new { reason = "Blurry photos, please retake" }),
            seller.Post($"/api/seller/products/{productId}/archive"), seller.Post($"/api/seller/products/{productId}/archive"));
        var bad = res.Where(r => r.Status >= 500).Select(r => r.ToString()).ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
        Assert.Contains(await ApiFactory.DbScalarAsync<string>("SELECT status FROM products WHERE id = @productId", new { productId }), new[] { "approved", "rejected", "archived" });
    }

    [Fact]
    public async Task Notifications_stay_fast_with_thousands()
    {
        var me = await LoginPhone("9880000822", "Many Notes");
        const string digits = "(SELECT 0 d UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9)";
        var nums = $"(SELECT a.d + b.d*10 + c.d*100 + e.d*1000 AS g FROM {digits} a, {digits} b, {digits} c, {digits} e) t WHERE t.g < 5000";
        await ApiFactory.DbExecAsync($"INSERT INTO notifications (id, user_id, event, channel, recipient, subject, body, link, variables, status, attempts, error, created_at, sent_at) SELECT UUID(), @uid, 'order_placed', 'inapp', '', CONCAT('Note ', t.g), REPEAT('b', 100), '', CAST('{{}}' AS JSON), 'sent', 1, '', DATE_SUB(UTC_TIMESTAMP(6), INTERVAL t.g SECOND), UTC_TIMESTAMP(6) FROM {nums}", new { uid = me.Id });
        var slow = new List<string>();
        foreach (var path in new[] { "/api/notifications", "/api/notifications?page=50", "/api/notifications/unread-count" })
        {
            long best = long.MaxValue;  // the best of up to three tries: a slow query stays slow, a busy machine or a one-off pause does not
            for (var attempt = 0; attempt < 3 && best > 1000; attempt++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var r = await me.Get(path);
                sw.Stop();
                Assert.True(r.Status == 200 || r.Status == 404, path + " " + r.ToString());
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            if (best > 1000) slow.Add($"{path} {best}ms");
        }
        Assert.True(slow.Count == 0, string.Join("; ", slow));
    }

    [Fact]
    public async Task Expiry_job_run_by_several_workers_and_a_cancel_gives_stock_back_once()
    {
        await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000395", "expire-shirt");
        var buyer = await LoginPhone("9620000395", "Expire Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var before = await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId });
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 2 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var oid = Guid.Parse(o.Json["order"]!["id"]!.GetValue<string>());
        Assert.Equal(before - 2, await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }));
        await ApiFactory.DbExecAsync("UPDATE orders SET status = 'pending_payment', payment_method = 'online', payment_status = 'pending', payment_expires_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 1 MINUTE) WHERE id = @oid", new { oid });
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'pending_payment' WHERE order_id = @oid", new { oid });
        async Task<int> Expire()
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<BAL.Interface.IOrdersBAL>().ExpireUnpaidOrdersAsync();
        }
        var all = await Task.WhenAll(Expire().ContinueWith(t => t.Exception?.Message ?? "ok"), Expire().ContinueWith(t => t.Exception?.Message ?? "ok"), Expire().ContinueWith(t => t.Exception?.Message ?? "ok"),
            buyer.Post($"/api/orders/{oid}/cancel", new { reason = "Changed my mind" }).ContinueWith(t => t.Result.Status >= 500 ? t.Result.ToString() : "ok"));
        Assert.All(all, x => Assert.Equal("ok", x));
        Assert.Equal(before, await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }));
        _ = productId;
    }

    [Fact]
    public async Task Seller_ship_and_cancel_and_admin_cancel_and_customer_cancel_at_once_give_no_server_error()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000396", "ship-shirt");
        var seller = await LoginPhone("9400000396", "Kovai Owner");
        var buyer = await LoginPhone("9620000396", "Ship Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var stock0 = await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId });
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var oid = o.Json["order"]!["id"]!.GetValue<string>();
        var sub = await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @oid", new { oid });
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sub}/confirm")).Status);
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sub}/pack")).Status);
        var res = await Task.WhenAll(
            seller.Post($"/api/seller/orders/{sub}/ship", new { courier_name = "DTDC", tracking_number = "AWB777" }),
            seller.Post($"/api/seller/orders/{sub}/ship", new { courier_name = "DTDC", tracking_number = "AWB777" }),
            seller.Post($"/api/seller/orders/{sub}/cancel", new { reason = "Out of stock at the store" }),
            admin.Post($"/api/admin/sub-orders/{sub}/cancel", new { reason = "Customer asked to cancel" }),
            buyer.Post($"/api/orders/{oid}/cancel", new { reason = "Changed my mind" }));
        var bad = res.Where(r => r.Status >= 500).Select((r, n) => n + ":" + r.ToString()).ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
        var status = await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @sub", new { sub });
        var stock = await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId });
        Assert.Equal(status == "cancelled" ? stock0 : stock0 - 1, stock);
        _ = productId;
    }

    [Fact]
    public async Task Redeeming_points_five_times_at_once_never_spends_more_than_the_balance()
    {
        var admin = await Admin();
        var u = await LoginPhone("9880000811", "Points Racer");
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, min_redeem_points = 100, max_redeem_percent = 50, point_value_paise = 100 } })).Status);
        Assert.Equal(200, (await admin.Post("/api/admin/growth/loyalty/adjust", new { user_id = u.Id, points = 300, note = "Goodwill" })).Status);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => u.Post("/api/loyalty/redeem", new { points = 100 })));
        Assert.All(results, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(3, results.Count(x => x.Status == 200));
        Assert.Equal(3, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM coupons WHERE only_user_id = @id", new { id = u.Id }));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @id", new { id = u.Id }));
    }

    [Fact]
    public async Task Overlapping_bulk_stock_edits_in_opposite_order_never_fail_with_a_server_error()
    {
        var (vid, productId, sellerId) = await CheckoutRulesTests.ShirtInStock("9400000812", "bulk-order-race");
        var ids = new List<Guid> { vid };
        for (var n = 1; n <= 5; n++)
        {
            var id = Guid.NewGuid(); ids.Add(id);
            await ApiFactory.DbExecAsync(
                "INSERT INTO variants (id, product_id, seller_id, sku, options, mrp_paise, price_paise, stock, weight_grams, net_qty, is_active, created_at, updated_at) " +
                "VALUES (@id, @productId, @sellerId, @sku, CAST('{}' AS JSON), 200000, 100000, 10, 500, NULL, 1, UTC_TIMESTAMP(), UTC_TIMESTAMP())",
                new { id, productId, sellerId, sku = "BULK-RACE-" + n });
        }
        var tn = await LoginPhone("9400000812", "Bulk Racer");
        var fwd = ids.Select(i => i.ToString()).ToArray(); var rev = fwd.Reverse().ToArray();
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(n => tn.Post("/api/seller/variants/bulk-edit", new { variant_ids = n % 2 == 0 ? fwd : rev, action = "stock_add", value = 1, dry_run = false })));
        Assert.All(results, x => Assert.True(x.Status < 500, x.ToString()));
        var ok = results.Count(x => x.Status == 200);
        var stocks = await ApiFactory.DbQueryAsync<int>("SELECT stock FROM variants WHERE product_id = @productId", new { productId });
        Assert.All(stocks, st => Assert.Equal(10 + ok, st));
    }

    [Fact]
    public async Task Overlapping_csv_bulk_edits_in_opposite_row_order_never_fail_with_a_server_error()
    {
        var (vid, productId, sellerId) = await CheckoutRulesTests.ShirtInStock("9400000813", "bulk-csv-race");
        var ids = new List<Guid> { vid };
        for (var n = 1; n <= 5; n++)
        {
            var id = Guid.NewGuid(); ids.Add(id);
            await ApiFactory.DbExecAsync(
                "INSERT INTO variants (id, product_id, seller_id, sku, options, mrp_paise, price_paise, stock, weight_grams, net_qty, is_active, created_at, updated_at) " +
                "VALUES (@id, @productId, @sellerId, @sku, CAST('{}' AS JSON), 200000, 100000, 10, 500, NULL, 1, UTC_TIMESTAMP(), UTC_TIMESTAMP())",
                new { id, productId, sellerId, sku = "CSV-RACE-" + n });
        }
        var tn = await LoginPhone("9400000813", "Csv Racer");
        static MultipartFormDataContent Up(string csv) { var f = new MultipartFormDataContent(); f.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(csv)), "file", "v.csv"); return f; }
        string Csv(IEnumerable<Guid> order) => "id,stock\n" + string.Join("\n", order.Select(i => $"{i},25")) + "\n";
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(n => tn.Post("/api/seller/variants/bulk-edit.csv?dry_run=false", Up(Csv(n % 2 == 0 ? ids : Enumerable.Reverse(ids))))));
        Assert.All(results, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Contains(results, x => x.Status == 200);
        var stocks = await ApiFactory.DbQueryAsync<int>("SELECT stock FROM variants WHERE product_id = @productId", new { productId });
        Assert.All(stocks, st => Assert.Equal(25, st));
    }

    [Fact]
    public async Task Unconfirmed_sweep_run_by_several_workers_and_customer_cancels_at_once_never_fail_and_give_stock_back_once()
    {
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000814", "unconfirmed-race");
        var buyers = new List<(Api B, string OrderId)>();
        for (var n = 0; n < 5; n++)
        {
            var b = await LoginPhone("96200008" + (20 + n), "Sweep Buyer " + n);
            var addr = await AddAddress(b, state: "33");
            await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            var r = await b.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(r.Status == 201, r.ToString());
            buyers.Add((b, r.Json["order"]!["id"]!.GetValue<string>()));
        }
        var before = await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId });
        Assert.Equal(5, 10 - before);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET created_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 80 HOUR) WHERE order_id IN (SELECT id FROM orders WHERE user_id IN (SELECT id FROM users WHERE phone LIKE '96200008%'))");
        async Task<string> Sweep()
        {
            try { using var scope = Factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<BAL.Interface.IOrdersBAL>().CancelUnconfirmedAsync(); return "ok"; }
            catch (Exception e) { return e.Message; }
        }
        var tasks = new List<Task<string>> { Sweep(), Sweep(), Sweep() };
        tasks.AddRange(buyers.Select(x => x.B.Post($"/api/orders/{x.OrderId}/cancel", new { reason = "Changed my mind" }).ContinueWith(t => t.Result.Status >= 500 ? t.Result.ToString() : "ok")));
        var all = await Task.WhenAll(tasks);
        Assert.All(all, x => Assert.Equal("ok", x));
        Assert.Equal(10, await ApiFactory.DbScalarAsync<long>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }));
        _ = productId;
    }

    [Fact]
    public async Task Deal_sync_ending_deals_while_orders_are_placed_never_fails_with_a_server_error()
    {
        var (variantId, productId, sellerId) = await CheckoutRulesTests.ShirtInStock("9400000815", "deal-sync-race");
        await ApiFactory.DbExecAsync(
            "INSERT INTO deals (id, seller_id, product_id, variant_id, kind, deal_price_paise, regular_price_paise, starts_at, ends_at, sold_qty, status, note) " +
            "VALUES (@id, @sellerId, @productId, @variantId, 'lightning', 100000, 200000, @s, @e, 0, 'active', '')",
            new { id = Guid.NewGuid(), sellerId, productId, variantId, s = DateTime.UtcNow.AddHours(-2), e = DateTime.UtcNow.AddMinutes(-1) });
        var buyers = new List<(Api B, string Addr)>();
        for (var n = 0; n < 6; n++)
        {
            var b = await LoginPhone("96200008" + (30 + n), "Deal Buyer " + n);
            var addr = await AddAddress(b, state: "33");
            await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            buyers.Add((b, addr));
        }
        async Task<string> Sync()
        {
            try { using var scope = Factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<BAL.Interface.IDealSync>().SyncAsync(true); return "ok"; }
            catch (Exception e) { return e.Message; }
        }
        var tasks = new List<Task<string>> { Sync(), Sync(), Sync() };
        tasks.AddRange(buyers.Select(x => x.B.Post("/api/orders", new { address_id = x.Addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") }).ContinueWith(t => t.Result.Status >= 500 ? t.Result.ToString() : "ok")));
        var all = await Task.WhenAll(tasks);
        Assert.All(all, x => Assert.Equal("ok", x));
        Assert.Equal("ended", await ApiFactory.DbScalarAsync<string>("SELECT status FROM deals WHERE variant_id = @variantId", new { variantId }));
    }

    [Fact]
    public async Task Return_received_on_one_package_and_customer_cancel_of_another_at_once_never_fail()
    {
        var (varA, _, _) = await CheckoutRulesTests.ShirtInStock("9400000816", "recv-race-a");
        var (varB, _, _) = await CheckoutRulesTests.ShirtInStock("9400000817", "recv-race-b", "33KOVAI9876K1Z");
        var ownerA = await LoginPhone("9400000816", "Recv Owner A");
        var buyer = await LoginPhone("9620000842", "Recv Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        var order = r.Json["order"]!; var orderId = order["id"]!.GetValue<string>();
        var subs = order["sub_orders"]!.AsArray();
        Assert.Equal(2, subs.Count);
        string sidA = "", sidB = "";
        foreach (var sub in subs)
        {
            var id = sub!["id"]!.GetValue<string>();
            if ((await ownerA.Get($"/api/seller/orders/{id}")).Status == 200) sidA = id; else sidB = id;
        }
        Assert.NotEqual("", sidA); Assert.NotEqual("", sidB);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sidA}/confirm")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sidA}/pack")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sidA}/ship", new { courier_name = "DTDC", tracking_number = "AWB81" })).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sidA}/deliver")).Status);
        var line = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]![sidA]!.AsArray()[0]!;
        var ret = await buyer.Post("/api/returns", new { sub_order_id = sidA, items = new[] { new { order_item_id = line["order_item_id"]!.GetValue<string>(), qty = 1 } }, reason = "size_fit", refund_upi = "priya@okaxis" });
        Assert.True(ret.Status == 201, ret.ToString());
        var rid = ret.Json["id"]!.GetValue<string>();
        Assert.Equal(200, (await ownerA.Post($"/api/seller/returns/{rid}", new { action = "approve" })).Status);
        var res = await Task.WhenAll(
            ownerA.Post($"/api/seller/returns/{rid}", new { action = "received" }),
            buyer.Post($"/api/orders/{orderId}/cancel", new { sub_order_id = sidB, reason = "Changed my mind" }));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
    }

    [Fact]
    public async Task Publish_hide_and_delete_of_one_review_at_once_never_fail_and_pay_the_bonus_at_most_once()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000861", "review-race-shirt");
        var a = await LoginPhone("9770000861", "Review Racer");
        var addr = await AddAddress(a, state: "33");
        await a.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await a.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'delivered', delivered_at = UTC_TIMESTAMP(6) WHERE id = @sid", new { sid });
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, review_points = 25, review_min_chars = 5 } })).Status);
        var put = await a.Put("/api/catalog/products/review-race-shirt/reviews", new { rating = 5, title = "Good", body = "Lovely fabric and fit" });
        Assert.True(put.Status is 200 or 201, put.ToString());
        var rid = await ApiFactory.DbScalarAsync<string>("SELECT CAST(id AS CHAR) FROM reviews WHERE sub_order_id = @sid", new { sid });
        Assert.Equal(200, (await admin.Post($"/api/admin/reviews/{rid}/hide", new { })).Status);
        var calls = new List<Task<Res>>();
        for (var i = 0; i < 4; i++) calls.Add(admin.Post($"/api/admin/reviews/{rid}/publish", new { }));
        for (var i = 0; i < 2; i++) calls.Add(admin.Post($"/api/admin/reviews/{rid}/hide", new { }));
        calls.Add(a.Delete("/api/catalog/products/review-race-shirt/reviews"));
        var res = await Task.WhenAll(calls);
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.True(await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM loyalty_ledger WHERE sub_order_id = @sid AND kind = 'adjust'", new { sid }) <= 1);
    }

    [Fact]
    public async Task Return_approve_reject_cancel_and_receive_at_once_never_fail()
    {
        var (variantId, _, _) = await CheckoutRulesTests.ShirtInStock("9400000871", "return-race-shirt");
        var owner = await LoginPhone("9400000871", "Return Owner");
        var buyer = await LoginPhone("9620000871", "Return Racer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        var sid = r.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/confirm")).Status);
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/pack")).Status);
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "AWB87" })).Status);
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/deliver")).Status);
        var line = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]![sid]!.AsArray()[0]!;
        var ret = await buyer.Post("/api/returns", new { sub_order_id = sid, items = new[] { new { order_item_id = line["order_item_id"]!.GetValue<string>(), qty = 1 } }, reason = "size_fit", refund_upi = "priya@okaxis" });
        Assert.True(ret.Status == 201, ret.ToString());
        var rid = ret.Json["id"]!.GetValue<string>();
        var res = await Task.WhenAll(
            owner.Post($"/api/seller/returns/{rid}", new { action = "approve" }),
            owner.Post($"/api/seller/returns/{rid}", new { action = "approve" }),
            owner.Post($"/api/seller/returns/{rid}", new { action = "reject", note = "Used item" }),
            buyer.Post($"/api/returns/{rid}/cancel"),
            owner.Post($"/api/seller/returns/{rid}", new { action = "received" }));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
    }

    [Fact]
    public async Task Address_edit_delete_and_default_while_ordering_never_give_a_server_error()
    {
        var (variantId, _, _) = await CheckoutRulesTests.ShirtInStock("9400000881", "addr-race-shirt");
        var buyer = await LoginPhone("9620000881", "Address Racer");
        var a1 = await AddAddress(buyer, state: "33");
        var a2 = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        object Body(string name, string line) => new { full_name = name, phone = "9876500000", line1 = line, city = "Coimbatore", state_code = "33", pincode = "641001", is_default = true };
        var res = await Task.WhenAll(
            buyer.Post("/api/orders", new { address_id = a1, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") }),
            buyer.Delete($"/api/addresses/{a1}"), buyer.Delete($"/api/addresses/{a1}"),
            buyer.Put($"/api/addresses/{a2}", Body("Racer One", "12 Race Road")), buyer.Put($"/api/addresses/{a1}", Body("Racer Two", "1 Work Street")));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
    }

    [Fact]
    public async Task Ticket_replies_close_and_rating_at_once_never_give_a_server_error()
    {
        var admin = await Admin();
        var buyer = await LoginPhone("9620000891", "Ticket Racer");
        var r = await buyer.Post("/api/support/tickets", new { category = "order", subject = "Need invoice", message = "Please send the GST invoice" });
        Assert.True(r.Status == 201, r.ToString());
        var tid = r.Json["id"]!.GetValue<string>();
        var calls = new List<Task<Res>>();
        for (var i = 0; i < 3; i++) calls.Add(buyer.Post($"/api/support/tickets/{tid}/messages", new { body = $"Any update {i}?" }));
        for (var i = 0; i < 2; i++) calls.Add(admin.Post($"/api/admin/tickets/{tid}/reply", new { body = $"Looking into it {i}", status = "resolved" }));
        calls.Add(buyer.Post($"/api/support/tickets/{tid}/close")); calls.Add(buyer.Post($"/api/support/tickets/{tid}/close"));
        calls.Add(buyer.Post($"/api/support/tickets/{tid}/rating", new { rating = 2, comment = "slow" }));
        calls.Add(buyer.Post($"/api/support/tickets/{tid}/rating", new { rating = 5, comment = "fine" }));
        calls.Add(buyer.Post("/api/notifications/read-all")); calls.Add(buyer.Post("/api/notifications/read-all"));
        var res = await Task.WhenAll(calls);
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.True(res.Skip(7).Take(2).Count(x => x.Status == 200) <= 1);
    }

    [Fact]
    public async Task Coupon_edits_while_customers_order_never_fail_and_count_every_use()
    {
        var admin = await Admin();
        var (variantId, _, _) = await CheckoutRulesTests.ShirtInStock("9400000901", "coupon-edit-shirt");
        object Body(int i) => new { code = "EDITME", description = "", kind = "flat", value = 500 + i * 100, min_order_paise = 0, usage_limit = 50 - i, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false };
        var made = await admin.Post("/api/admin/coupons", Body(0));
        Assert.Equal(201, made.Status);
        var cid = made.Json["id"]!.GetValue<string>();
        var calls = new List<Task<Res>>();
        for (var i = 0; i < 4; i++)
        {
            var b = await LoginPhone($"96200009{i:00}", $"Coupon Editor {i}");
            var addr = await AddAddress(b, state: "33");
            await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            calls.Add(b.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "EDITME" }));
        }
        for (var i = 0; i < 4; i++) calls.Add(admin.Put($"/api/admin/coupons/{cid}", Body(i)));
        var res = await Task.WhenAll(calls);
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.True(res.Skip(4).Any(x => x.Status == 200), string.Join(",", res.Skip(4).Select(x => x.Status)));
        var won = res.Take(4).Count(x => x.Status == 201);
        Assert.Equal(won, await ApiFactory.DbScalarAsync<int>("SELECT used_count FROM coupons WHERE code = 'EDITME'"));
    }

    [Fact]
    public async Task Payout_paid_send_and_cancel_at_once_never_fail_and_end_in_one_state()
    {
        var admin = await Admin();
        var user = await LoginPhone("9890000301");
        var sid = (await user.Post("/api/seller/register", new { display_name = "Payout Action Racer" })).Json["id"]!.GetValue<string>();
        using (var scope = Factory.Services.CreateScope())
        {
            var enc = scope.ServiceProvider.GetRequiredService<EncryptDecrypt>().Encrypt("123456789012");
            await ApiFactory.DbExecAsync("UPDATE sellers SET status='approved', bank_account_enc=@enc, bank_account_last4='0000', bank_ifsc='SYNT0001234', bank_holder_name='Synthetic Holder' WHERE id=@sid", new { enc, sid });
        }
        await ApiFactory.DbExecAsync("INSERT INTO seller_ledger(id,seller_id,kind,amount,description,available_at,created_at) VALUES (@lid,@sid,'adjustment',250000,'Race',DATE_SUB(UTC_TIMESTAMP(6),INTERVAL 1 DAY),UTC_TIMESTAMP(6))", new { lid = Guid.NewGuid(), sid });
        Assert.Equal(200, (await admin.Put("/api/admin/settings", new { payout_min_paise = 1000 })).Status);
        Assert.Equal(200, (await admin.Post("/api/admin/payouts/run", new { })).Status);
        var pid = await ApiFactory.DbScalarAsync<string>("SELECT CAST(id AS CHAR) FROM payouts WHERE seller_id = @sid", new { sid });
        var res = await Task.WhenAll(
            admin.Post($"/api/admin/payouts/{pid}/paid", new { utr = "UTR123456" }), admin.Post($"/api/admin/payouts/{pid}/paid", new { utr = "UTR123456" }),
            admin.Post($"/api/admin/payouts/{pid}/cancel", new { }), admin.Post($"/api/admin/payouts/{pid}/cancel", new { }),
            admin.Post($"/api/admin/payouts/{pid}/send", new { }));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        var status = await ApiFactory.DbScalarAsync<string>("SELECT status FROM payouts WHERE id = @pid", new { pid });
        var tied = await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM seller_ledger WHERE payout_id = @pid", new { pid });
        if (status == "cancelled") Assert.Equal(0, tied); else Assert.True(tied >= 1, $"{status} {tied}");
    }

    [Fact]
    public async Task Many_gift_card_redeems_and_a_void_at_once_never_exceed_the_balance()
    {
        var admin = await Admin();
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { gift_cards = new { enabled = true, min_paise = 10000, max_paise = 100000 } })).Status);
        var made = await admin.Post("/api/admin/growth/gift-cards", new { amount_paise = 20000 });
        var card = made.Json["items"]![0]!;
        var code = card["code"]!.GetValue<string>(); var id = card["id"]!.GetValue<string>();
        var calls = new List<Task<Res>>();
        for (var i = 0; i < 6; i++)
        {
            var b = await LoginPhone($"97700009{i:00}", $"Gift {i}");
            calls.Add(b.Post("/api/gift-cards/redeem", new { code, amount_paise = 5000 }));
        }
        calls.Add(admin.Post($"/api/admin/growth/gift-cards/{id}/void", new { }));
        var res = await Task.WhenAll(calls);
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        var ok = res.Take(6).Count(x => x.Status == 200);
        Assert.True(ok <= 4, ok.ToString());
        var used = await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount_paise),0) FROM gift_card_uses");
        var bal = await ApiFactory.DbScalarAsync<long>("SELECT balance_paise FROM gift_cards WHERE code = @code", new { code });
        Assert.Equal(ok * 5000L, used);
        Assert.Equal(20000L - used, bal);
    }

    [Fact]
    public async Task Same_role_created_five_times_at_once_gives_one_role()
    {
        var admin = await Admin();
        var res = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => admin.Post("/api/admin/roles", new { name = "Night desk", permissions = new[] { "orders" } })));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, res.Count(x => x.Status == 201));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM admin_roles WHERE LOWER(name) = 'night desk'"));
    }

    [Fact]
    public async Task Renaming_two_roles_to_the_same_name_at_once_keeps_names_unique()
    {
        var admin = await Admin();
        var a = (await admin.Post("/api/admin/roles", new { name = "Early desk", permissions = new[] { "orders" } })).Json["code"]!.GetValue<string>();
        var b = (await admin.Post("/api/admin/roles", new { name = "Late desk", permissions = new[] { "orders" } })).Json["code"]!.GetValue<string>();
        var res = await Task.WhenAll(new[] { a, b }.Select(c => admin.Put($"/api/admin/roles/{c}", new { name = "Shared desk", permissions = new[] { "orders" } })));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, res.Count(x => x.Status == 200));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM admin_roles WHERE name = 'Shared desk'"));
    }

    [Fact]
    public async Task Zones_created_at_once_with_the_same_pincode_give_one_zone()
    {
        var admin = await Admin();
        var res = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => admin.Post("/api/admin/delivery/zones", new { name = $"Racer {i}", city = "Salem", pincodes = new[] { "636001", "636002" }, is_active = true })));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, res.Count(x => x.Status == 201));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM delivery_zones WHERE city = 'Salem'"));
    }

    [Fact]
    public async Task Two_zones_edited_to_the_same_pincode_at_once_keep_pincodes_unique()
    {
        var admin = await Admin();
        var a = (await admin.Post("/api/admin/delivery/zones", new { name = "Edit A", city = "Erode", pincodes = new[] { "638001" }, is_active = true })).Json["id"]!.GetValue<string>();
        var b = (await admin.Post("/api/admin/delivery/zones", new { name = "Edit B", city = "Erode", pincodes = new[] { "638002" }, is_active = true })).Json["id"]!.GetValue<string>();
        var res = await Task.WhenAll(new[] { (a, "Edit A"), (b, "Edit B") }.Select(z => admin.Put($"/api/admin/delivery/zones/{z.Item1}", new { name = z.Item2, city = "Erode", pincodes = new[] { "638009" }, is_active = true })));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, res.Count(x => x.Status == 200));
    }

    [Fact]
    public async Task Registering_as_a_partner_five_times_at_once_gives_one_partner()
    {
        var admin = await Admin();
        Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { enabled = true, registration_open = true })).Status);
        var rider = await LoginPhone("9770001301", "Double Tap Rider");
        var res = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => rider.Post("/api/delivery/register", new { name = "Double Tap Rider", city = "Coimbatore", address = "12 Gandhi Road", vehicle_type = "bike", vehicle_no = "tn 38 ab 1234", license_no = "TN38 20190012345", id_proof_type = "aadhaar", id_proof_no = "234567890123" })));
        Assert.All(res, x => Assert.True(x.Status < 500, x.ToString()));
        Assert.Equal(1, res.Count(x => x.Status == 201));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM delivery_boys WHERE phone = '9770001301'"));
    }
}
