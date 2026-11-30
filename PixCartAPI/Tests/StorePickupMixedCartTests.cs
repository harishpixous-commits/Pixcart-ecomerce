using System.Text.Json.Nodes;
using BAL.Interface;
using Microsoft.Extensions.DependencyInjection;
namespace Tests;
/// <summary>Store pickup mixed carts: one seller pickup, another seller delivery.</summary>
public class StorePickupMixedCartTests(ApiFactory f) : ApiTest(f)
{
    private Api? _admin;

    [Fact]
    public async Task A_cart_with_a_pickup_seller_and_a_delivery_seller_splits_cleanly()
    {
        var admin = await Admin();
        var (variantA, _, sellerA) = await CheckoutRulesTests.ShirtInStock("9400000981", "mixed-shirt-a");
        var (variantB, _, _) = await CheckoutRulesTests.ShirtInStock("9400000982", "mixed-shirt-b", "33MIXED1234K1Z");
        var ownerA = await LoginPhone("9400000981", "Mixed Owner A");
        var buyer = await LoginPhone("9620000981", "Mixed Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var w = await ownerA.Post("/api/seller/warehouses", new JsonObject { ["code"] = "pick", ["name"] = "Synthetic Pickup Hub", ["line1"] = "1 Synthetic Road", ["city"] = "Bengaluru", ["state_code"] = "29",
            ["pincode"] = "560058", ["pickup_enabled"] = true, ["pickup_hours"] = "10 to 6", ["gstin"] = ValidGstin("29", "KOVAI1234K") });
        Assert.True(w.Status == 201, w.Text);
        var wid = w.Json.AsArray().Single(x => x!["code"]!.GetValue<string>() == "PICK")!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("INSERT INTO inventory_levels (variant_id, warehouse_id, quantity, updated_at) VALUES (@variantA, @wid, 3, UTC_TIMESTAMP(6))", new { variantA, wid });
        await buyer.Post("/api/cart/items", new { variant_id = variantA, qty = 1 });
        await buyer.Post("/api/cart/items", new { variant_id = variantB, qty = 1 });
        await admin.Put("/api/admin/growth/settings", new { store_pickup = new { enabled = true } });
        var pick = new JsonObject { [sellerA.ToString()] = wid };
        var q = (await buyer.Post("/api/checkout/quote", new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["pickup"] = pick.DeepClone() })).Json;
        var r = await buyer.Post("/api/orders", new JsonObject { ["address_id"] = addr, ["payment_method"] = "cod", ["idempotency_key"] = Guid.NewGuid().ToString("N"), ["pickup"] = pick.DeepClone(), ["expected_total"] = q["summary"]!["grand_total"]!.GetValue<long>() });
        Assert.True(r.Status == 201, r.Text);
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        var subs = (await buyer.Get($"/api/orders/{orderId}")).Json["sub_orders"]!.AsArray();
        Assert.Equal(2, subs.Count);
        Assert.Equal(1, subs.Count(s => s!["pickup"] is JsonObject));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM sub_orders WHERE order_id = @orderId AND seller_id = @sellerA", new { orderId, sellerA }));
        // the delivery seller's package is not a pickup one: it cannot be marked ready for pickup
        var other = subs.Single(s => s!["pickup"] is not JsonObject)!["id"]!.GetValue<string>();
        var ownerB = await LoginPhone("9400000982", "Mixed Owner B");
        await ownerB.Post($"/api/seller/orders/{other}/confirm");
        var bad = await ownerB.Post($"/api/seller/orders/{other}/ready-for-pickup");
        Assert.True(bad.Status is 400 or 404, bad.Text);
    }
}
