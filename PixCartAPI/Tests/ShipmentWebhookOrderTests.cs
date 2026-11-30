namespace Tests;
/// <summary>Courier events arrive late, out of order and at the same moment: a package never goes backwards and nothing answers 5xx.</summary>
public class ShipmentWebhookOrderTests(ApiFactory f) : ApiTest(f)
{
    private async Task<(Guid OrderId, Func<string, string, Task<int>> Track)> Shipped(string phone, string slug, string awb)
    {
        var admin = await Admin();
        var r = await admin.Put("/api/admin/integrations/shiprocket", new { values = new { email = "ship@example.com", password = "ship-pass-123", webhook_token = "ship-token-123" }, password = AdminPassword });
        Assert.True(r.Status == 200, r.ToString());
        var (variantId, _, _) = await CheckoutRulesTests.ShirtInStock(phone, slug);
        var buyer = await LoginPhone("96" + phone[2..], "Meena");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        var orderId = Guid.Parse(r.Json["order"]!["id"]!.GetValue<string>());
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'shipped', tracking_number = @awb WHERE order_id = @orderId", new { awb, orderId });
        async Task<int> Track(string status, string at)
        {
            var raw = "{\"awb\":\"" + awb + "\",\"current_status\":\"" + status + "\",\"current_timestamp\":\"" + at + "\"}";
            return (await Factory.Browser().SendAsync(HttpMethod.Post, "/api/webhooks/shiprocket", new StringContent(raw, System.Text.Encoding.UTF8, "application/json"), headers: new() { ["x-api-key"] = "ship-token-123" })).Status;
        }
        return (orderId, Track);
    }

    private static Task<string> StatusOf(Guid orderId) => ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE order_id = @orderId", new { orderId });

    [Fact]
    public async Task A_late_in_transit_or_return_event_never_undoes_delivered()
    {
        var (orderId, track) = await Shipped("9400000231", "ship-order-1", "AWB-ORD-1");
        Assert.Equal(200, await track("DELIVERED", "t3"));
        Assert.Equal(200, await track("IN TRANSIT", "t2"));
        Assert.Equal(200, await track("RTO DELIVERED", "t4"));
        Assert.Equal("delivered", await StatusOf(orderId));
    }

    [Fact]
    public async Task A_late_delivered_event_never_undoes_a_return_to_the_seller()
    {
        var (orderId, track) = await Shipped("9400000232", "ship-order-2", "AWB-ORD-2");
        Assert.Equal(200, await track("RTO DELIVERED", "t3"));
        Assert.Equal("cancelled", await StatusOf(orderId));
        Assert.Equal(200, await track("DELIVERED", "t4"));
        Assert.Equal("cancelled", await StatusOf(orderId));
    }

    [Fact]
    public async Task Many_courier_events_at_once_never_fail_and_end_in_one_state()
    {
        var (orderId, track) = await Shipped("9400000233", "ship-order-3", "AWB-ORD-3");
        var calls = Enumerable.Range(0, 4).SelectMany(i => new[] { track("DELIVERED", $"d{i}"), track("RTO DELIVERED", $"r{i}"), track("IN TRANSIT", $"s{i}") });
        var res = await Task.WhenAll(calls);
        Assert.All(res, s => Assert.Equal(200, s));
        Assert.Contains(await StatusOf(orderId), new[] { "delivered", "cancelled" });
    }
}
