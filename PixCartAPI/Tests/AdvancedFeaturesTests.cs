using System.Text.Json.Nodes;

namespace Tests;

public class AdvancedFeaturesTests(ApiFactory f) : ApiTest(f)
{
    [Fact]
    public async Task Pincode_lookup_returns_state_for_known_prefix()
    {
        var c = Factory.CreateClient();
        var r = await c.GetAsync("/api/pincode/600001");
        Assert.Equal(200, (int)r.StatusCode);
        var json = JsonNode.Parse(await r.Content.ReadAsStringAsync())!;
        Assert.Equal("33", json["state_code"]!.GetValue<string>());
        Assert.Equal("Tamil Nadu", json["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Pincode_lookup_returns_404_for_unmapped_pincode()
    {
        var c = Factory.CreateClient();
        Assert.Equal(404, (int)(await c.GetAsync("/api/pincode/999999")).StatusCode);
    }

    [Fact]
    public async Task Bulk_approve_products_succeeds_for_pending_listings()
    {
        var admin = await Admin();
        var (_, p1, _) = await CheckoutRulesTests.ShirtInStock("9400009910", "bulk-shirt-1", "33BULKA1234K1Z");
        var (_, p2, _) = await CheckoutRulesTests.ShirtInStock("9400009911", "bulk-shirt-2", "33BULKB1234K1Z");
        await ApiFactory.DbExecAsync("UPDATE products SET status = 'pending' WHERE id IN (@a, @b)", new { a = p1, b = p2 });

        var r = await admin.Post("/api/admin/products/bulk-action", new { action = "approve", product_ids = new[] { p1, p2 } });
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal(2, r.Json["succeeded"]!.GetValue<int>());
        Assert.Equal(0, r.Json["skipped"]!.GetValue<int>());
    }

    [Fact]
    public async Task Bulk_reject_skips_already_rejected()
    {
        var admin = await Admin();
        var (_, pid, _) = await CheckoutRulesTests.ShirtInStock("9400009912", "bulk-rej-shirt", "33BULKC1234K1Z");
        await ApiFactory.DbExecAsync("UPDATE products SET status = 'rejected' WHERE id = @pid", new { pid });

        var r = await admin.Post("/api/admin/products/bulk-action", new { action = "reject", product_ids = new[] { pid }, reason = "Duplicate listing" });
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal(0, r.Json["succeeded"]!.GetValue<int>());
        Assert.Equal(1, r.Json["skipped"]!.GetValue<int>());
    }

    [Fact]
    public async Task Notification_preferences_round_trip()
    {
        var buyer = await LoginPhone("9620009910", "Prefs Buyer");
        var defaults = await buyer.Get("/api/notifications/preferences");
        Assert.True(defaults.Status == 200, defaults.ToString());
        Assert.True(defaults.Json["order_updates"]!["push"]!.GetValue<bool>());

        var updated = await buyer.Put("/api/notifications/preferences", new
        {
            order_updates = new { push = true, email = true, sms = false },
            promotions = new { push = false, email = false, sms = false },
        });
        Assert.True(updated.Status == 200, updated.ToString());
        Assert.False(updated.Json["promotions"]!["push"]!.GetValue<bool>());

        var reloaded = await buyer.Get("/api/notifications/preferences");
        Assert.False(reloaded.Json["promotions"]!["push"]!.GetValue<bool>());
        Assert.True(reloaded.Json["order_updates"]!["push"]!.GetValue<bool>());
    }
}
