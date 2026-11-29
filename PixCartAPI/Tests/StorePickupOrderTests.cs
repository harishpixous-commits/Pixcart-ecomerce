using System.Text.Json.Nodes;
namespace Tests;
/// <summary>Store pickup step 2b: a package chosen for pickup is placed with no delivery fee, no interstate tax, and stock from that warehouse.</summary>
public class StorePickupOrderTests(ApiFactory f) : ApiTest(f)
{
    private JsonObject Wh() => new() { ["code"] = "pick", ["name"] = "Synthetic Pickup Hub", ["line1"] = "1 Synthetic Road", ["city"] = "Bengaluru", ["state_code"] = "29", ["pincode"] = "560058",
        ["pickup_enabled"] = true, ["pickup_hours"] = "10 to 6", ["gstin"] = ValidGstin("29", "KOVAI1234K") };

    private async Task<(Api Admin, Api Buyer, string Addr, Guid Variant, string Wid, string SellerId)> Ready(string ownerPhone, string buyerPhone, string slug)
    {
        var admin = await Admin();
        var (variantId, _, sellerId) = await CheckoutRulesTests.ShirtInStock(ownerPhone, slug);
        var owner = await LoginPhone(ownerPhone, "Pickup Owner");
        var buyer = await LoginPhone(buyerPhone, "Pickup Buyer");
        var addr = await AddAddress(buyer, state: "33");   // Tamil Nadu buyer, Karnataka pickup point
        var r = await owner.Post("/api/seller/warehouses", Wh());
        Assert.True(r.Status == 201, r.Text);
        var wid = r.Json.AsArray().Single(x => x!["code"]!.GetValue<string>() == "PICK")!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("INSERT INTO inventory_levels (variant_id, warehouse_id, quantity, updated_at) VALUES (@variantId, @wid, 3, UTC_TIMESTAMP(6))", new { variantId, wid });
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        return (admin, buyer, addr, variantId, wid, sellerId.ToString());
    }

    [Fact]
    public async Task A_pickup_package_has_no_delivery_fee_no_igst_and_takes_stock_from_the_chosen_warehouse()
    {
        var (admin, buyer, addr, variantId, wid, sellerId) = await Ready("9400000941", "9620000941", "pickup-ord-shirt");
        await admin.Put("/api/admin/growth/settings", new { store_pickup = new { enabled = true } });
        Assert.Equal(200, (await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 5_000_000 } })).Status);   // nothing is free by the threshold
        try { await Body(buyer, addr, variantId, wid, sellerId); }
        finally { await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 49900 } }); }
    }

    private static async Task Body(Api buyer, string addr, Guid variantId, string wid, string sellerId)
    {
        var pick = new JsonObject { [sellerId] = wid };
        var plain = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json;
        var fee = plain["groups"]![0]!["shipping_fee"]!.GetValue<long>();
        Assert.True(fee > 0);
        var q = (await buyer.Post("/api/checkout/quote", new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["pickup"] = pick.DeepClone() })).Json;
        Assert.Equal(0, q["groups"]![0]!["shipping_fee"]!.GetValue<long>());
        Assert.Equal(fee, plain["summary"]!["grand_total"]!.GetValue<long>() - q["summary"]!["grand_total"]!.GetValue<long>());

        var r = await buyer.Post("/api/orders", new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["idempotency_key"] = Guid.NewGuid().ToString("N"), ["pickup"] = pick.DeepClone(), ["expected_total"] = q["summary"]!["grand_total"]!.GetValue<long>() });
        Assert.True(r.Status == 201, r.Text);
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        Assert.Equal(0, r.Json["order"]!["shipping_total"]!.GetValue<long>());
        var q1 = new { orderId };
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT is_pickup FROM sub_orders WHERE order_id = @orderId", q1));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT is_interstate FROM sub_orders WHERE order_id = @orderId", q1));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT shipping_fee FROM sub_orders WHERE order_id = @orderId", q1));
        Assert.Equal(Guid.Parse(wid), await ApiFactory.DbScalarAsync<Guid>("SELECT warehouse_id FROM sub_orders WHERE order_id = @orderId", q1));
        Assert.Equal(2, await ApiFactory.DbScalarAsync<int>("SELECT quantity FROM inventory_levels WHERE variant_id = @variantId AND warehouse_id = @wid", new { variantId, wid }));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(oi.igst), 0) FROM order_items oi JOIN sub_orders s ON s.id = oi.sub_order_id WHERE s.order_id = @orderId", new { orderId }));
    }

    [Fact]
    public async Task Pickup_is_refused_when_off_or_the_point_does_not_qualify()
    {
        var (admin, buyer, addr, variantId, wid, sellerId) = await Ready("9400000942", "9620000942", "pickup-ord2-shirt");
        var body = (JsonObject pick) => new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["pickup"] = pick };
        var off = await buyer.Post("/api/checkout/quote", body(new JsonObject { [sellerId] = wid }));
        Assert.Equal(400, off.Status); Assert.Equal("pickup_off", off.ErrorCode);
        await admin.Put("/api/admin/growth/settings", new { store_pickup = new { enabled = true } });
        Assert.Equal(400, (await buyer.Post("/api/checkout/quote", body(new JsonObject { [sellerId] = Guid.NewGuid().ToString() }))).Status);   // not this seller's point
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 4 });   // 5 in the cart, 3 at the point
        var r = await buyer.Post("/api/orders", new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["idempotency_key"] = Guid.NewGuid().ToString("N"), ["pickup"] = new JsonObject { [sellerId] = wid } });
        Assert.Equal(400, r.Status); Assert.Equal("pickup_no_stock", r.ErrorCode);
        Assert.Equal(3, await ApiFactory.DbScalarAsync<int>("SELECT quantity FROM inventory_levels WHERE variant_id = @variantId AND warehouse_id = @wid", new { variantId, wid }));
    }
}
