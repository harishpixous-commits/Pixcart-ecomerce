using System.Text.Json.Nodes;
namespace Tests;
/// <summary>Store pickup step 3: ready for pickup, handover by code, no courier for a pickup package.</summary>
public class StorePickupHandoverTests(ApiFactory f) : ApiTest(f)
{
    private async Task<(Api Seller, Api Buyer, string OrderId, string Sub)> PickupOrder(string ownerPhone, string buyerPhone, string slug)
    {
        var admin = await Admin();
        var (variantId, _, sellerId) = await CheckoutRulesTests.ShirtInStock(ownerPhone, slug);
        var owner = await LoginPhone(ownerPhone, "Handover Owner");
        var buyer = await LoginPhone(buyerPhone, "Handover Buyer");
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

    private static async Task<JsonNode> Pk(Api buyer, string orderId) => (await buyer.Get($"/api/orders/{orderId}")).Json["sub_orders"]![0]!;

    [Fact]
    public async Task A_pickup_package_has_no_courier_and_is_handed_over_with_the_customers_code()
    {
        var (seller, buyer, orderId, sub) = await PickupOrder("9400000951", "9620000951", "handover-shirt");
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sub}/confirm")).Status);
        var pk = await Pk(buyer, orderId);
        Assert.True(pk["is_pickup"]!.GetValue<bool>());
        Assert.Equal("10 to 6", pk["pickup"]!["hours"]!.GetValue<string>());
        Assert.Equal("", pk["pickup"]!["code"]!.GetValue<string>());   // no code before it is ready
        var ship = await seller.Post($"/api/seller/orders/{sub}/ship", new { courier_name = "DTDC", tracking_number = "ABC1234" });
        Assert.True(ship.Status >= 400 && ship.ErrorCode == "pickup_order", ship.Text);
        var dlv = await seller.Post($"/api/seller/orders/{sub}/deliver");
        Assert.True(dlv.Status >= 400 && dlv.ErrorCode == "pickup_order", dlv.Text);

        var ready = await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup");
        Assert.True(ready.Status == 200, ready.Text);
        Assert.Equal("packed", ready.Json["status"]!.GetValue<string>());
        Assert.True(ready.Json["is_pickup"]!.GetValue<bool>());
        Assert.NotNull(ready.Json["pickup_ready_at"]);
        Assert.DoesNotContain("delivery_otp", ready.Text);   // the seller is not shown the code
        var code = (await Pk(buyer, orderId))["pickup"]!["code"]!.GetValue<string>();
        Assert.Matches(@"^\d{6}$", code);
        Assert.Equal(400, (await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup")).Status);   // not twice

        var wrong = code == "000000" ? "111111" : "000000";
        var bad = await seller.Post($"/api/seller/orders/{sub}/handover", new { code = wrong });
        Assert.Equal(400, bad.Status); Assert.Equal("wrong_code", bad.ErrorCode);
        Assert.Equal("packed", (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>());
        var done = await seller.Post($"/api/seller/orders/{sub}/handover", new { code });
        Assert.True(done.Status == 200, done.Text);
        Assert.Equal("delivered", done.Json["status"]!.GetValue<string>());
        Assert.NotNull(done.Json["delivered_at"]);
        pk = await Pk(buyer, orderId);
        Assert.Equal("delivered", pk["status"]!.GetValue<string>());
        Assert.Equal("", pk["pickup"]!["code"]!.GetValue<string>());
        Assert.Equal(400, (await seller.Post($"/api/seller/orders/{sub}/handover", new { code })).Status);
    }

    [Fact]
    public async Task Handover_is_refused_before_the_package_is_ready()
    {
        var (seller, _, _, sub) = await PickupOrder("9400000952", "9620000952", "handover2-shirt");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        var r = await seller.Post($"/api/seller/orders/{sub}/handover", new { code = "123456" });
        Assert.Equal(400, r.Status); Assert.Equal("not_ready", r.ErrorCode);
    }
}
