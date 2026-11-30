using System.Text.Json.Nodes;
using BAL.Interface;
using Microsoft.Extensions.DependencyInjection;
namespace Tests;
/// <summary>Store pickup hardening: handover code throttle, double taps, handover and the hold sweep at once.</summary>
public class StorePickupHardeningTests(ApiFactory f) : ApiTest(f)
{
    private Api? _admin;

    private async Task<(Api Seller, Api Buyer, string OrderId, string Sub)> PickupOrder(string ownerPhone, string buyerPhone, string slug)
    {
        var admin = _admin ??= await Admin();
        var (variantId, _, sellerId) = await CheckoutRulesTests.ShirtInStock(ownerPhone, slug);
        var owner = await LoginPhone(ownerPhone, "Hardening Owner");
        var buyer = await LoginPhone(buyerPhone, "Hardening Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var w = await owner.Post("/api/seller/warehouses", new JsonObject { ["code"] = "pick", ["name"] = "Synthetic Pickup Hub", ["line1"] = "1 Synthetic Road", ["city"] = "Bengaluru", ["state_code"] = "29",
            ["pincode"] = "560058", ["pickup_enabled"] = true, ["pickup_hours"] = "10 to 6", ["gstin"] = ValidGstin("29", "KOVAI1234K") });
        Assert.True(w.Status == 201, w.Text);
        var wid = w.Json.AsArray().Single(x => x!["code"]!.GetValue<string>() == "PICK")!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("INSERT INTO inventory_levels (variant_id, warehouse_id, quantity, updated_at) VALUES (@variantId, @wid, 3, UTC_TIMESTAMP(6))", new { variantId, wid });
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        await admin.Put("/api/admin/growth/settings", new { store_pickup = new { enabled = true } });
        var pick = new JsonObject { [sellerId.ToString()] = wid };
        var q = (await buyer.Post("/api/checkout/quote", new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["pickup"] = pick.DeepClone() })).Json;
        var r = await buyer.Post("/api/orders", new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["idempotency_key"] = Guid.NewGuid().ToString("N"), ["pickup"] = pick.DeepClone(), ["expected_total"] = q["summary"]!["grand_total"]!.GetValue<long>() });
        Assert.True(r.Status == 201, r.Text);
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        var sub = (await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @orderId", new { orderId })).ToString();
        return (owner, buyer, orderId, sub);
    }

    private static async Task<string> Code(Api buyer, string orderId) => (await buyer.Get($"/api/orders/{orderId}")).Json["sub_orders"]![0]!["pickup"]!["code"]!.GetValue<string>();

    [Fact]
    public async Task Wrong_handover_codes_are_throttled_and_even_the_right_code_waits()
    {
        var (seller, buyer, orderId, sub) = await PickupOrder("9400000971", "9620000971", "harden-shirt-a");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup")).Status);
        var code = await Code(buyer, orderId);
        var wrong = code == "000000" ? "111111" : "000000";
        for (var i = 0; i < 6; i++)
        {
            var bad = await seller.Post($"/api/seller/orders/{sub}/handover", new { code = wrong });
            Assert.True(bad.Status == 400 && bad.ErrorCode == "wrong_code", bad.Text);
        }
        var late = await seller.Post($"/api/seller/orders/{sub}/handover", new { code });
        Assert.Equal(429, late.Status);
        Assert.Equal("packed", (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Double_taps_on_ready_and_handover_give_one_code_and_one_delivery()
    {
        var (seller, buyer, orderId, sub) = await PickupOrder("9400000972", "9620000972", "harden-shirt-b");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        var ready = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => seller.Post($"/api/seller/orders/{sub}/ready-for-pickup")));
        Assert.Equal([200, 400, 400, 400], ready.Select(r => r.Status).Order().ToArray());
        var code = await Code(buyer, orderId);
        var done = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => seller.Post($"/api/seller/orders/{sub}/handover", new { code })));
        Assert.Equal([200, 400, 400, 400], done.Select(r => r.Status).Order().ToArray());
        Assert.Equal("delivered", (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Handover_and_the_hold_sweep_at_once_end_in_one_state()
    {
        var (seller, buyer, orderId, sub) = await PickupOrder("9400000973", "9620000973", "harden-shirt-c");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup");
        var code = await Code(buyer, orderId);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET ready_for_pickup_at = UTC_TIMESTAMP(6) - INTERVAL 9 DAY WHERE id = @sub", new { sub });
        async Task<int> Sweep() { using var scope = Factory.Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().CancelUncollectedPickupsAsync(); }
        var hand = seller.Post($"/api/seller/orders/{sub}/handover", new { code });
        var sweep = Sweep();
        await Task.WhenAll(hand, sweep);
        var state = (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>();
        Assert.Contains(state, new[] { "delivered", "cancelled" });
        Assert.Equal(state == "delivered", hand.Result.Status == 200);
        Assert.Equal(state == "cancelled" ? 1 : 0, sweep.Result);
    }
}
