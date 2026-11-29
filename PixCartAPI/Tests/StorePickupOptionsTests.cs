using System.Text.Json.Nodes;
namespace Tests;
public class StorePickupOptionsTests(ApiFactory f) : ApiTest(f)
{
    private static JsonObject Wh(Action<JsonObject>? more = null)
    {
        var w = new JsonObject { ["code"] = "pick", ["name"] = "Synthetic Pickup Hub", ["line1"] = "1 Synthetic Road", ["city"] = "Coimbatore", ["state_code"] = "33", ["pincode"] = "641001" };
        more?.Invoke(w);
        return w;
    }

    [Fact]
    public async Task Pickup_options_follow_the_switch_the_warehouse_flag_and_stock()
    {
        var admin = await Admin();
        var (variantId, _, _) = await CheckoutRulesTests.ShirtInStock("9400000931", "pickup-opt-shirt");
        var owner = await LoginPhone("9400000931", "Pickup Owner");
        var buyer = await LoginPhone("9620000931", "Pickup Buyer");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 2 });
        Assert.Equal(401, (await Factory.Browser().Get("/api/checkout/pickup-options")).Status);

        var off = (await buyer.Get("/api/checkout/pickup-options")).Json;
        Assert.False(off["enabled"]!.GetValue<bool>()); Assert.Empty(off["packages"]!.AsArray());

        await admin.Put("/api/admin/growth/settings", new { store_pickup = new { enabled = true } });
        var on = (await buyer.Get("/api/checkout/pickup-options")).Json;
        Assert.True(on["enabled"]!.GetValue<bool>()); Assert.Single(on["packages"]!.AsArray());
        Assert.False(on["packages"]![0]!["can_pick_up"]!.GetValue<bool>());

        var r = await owner.Post("/api/seller/warehouses", Wh(x => { x["pickup_enabled"] = true; x["pickup_hours"] = "Mon to Sat, 10am to 6pm"; }));
        Assert.True(r.Status == 201, r.Text);
        var wid = r.Json.AsArray().Single(x => x!["code"]!.GetValue<string>() == "PICK")!["id"]!.GetValue<string>();
        Assert.False((await buyer.Get("/api/checkout/pickup-options")).Json["packages"]![0]!["can_pick_up"]!.GetValue<bool>());  // no stock there yet

        await ApiFactory.DbExecAsync("INSERT INTO inventory_levels (variant_id, warehouse_id, quantity, updated_at) VALUES (@variantId, @wid, 1, UTC_TIMESTAMP(6))", new { variantId, wid });
        Assert.False((await buyer.Get("/api/checkout/pickup-options")).Json["packages"]![0]!["can_pick_up"]!.GetValue<bool>());  // 1 of 2
        await ApiFactory.DbExecAsync("UPDATE inventory_levels SET quantity = 2 WHERE variant_id = @variantId AND warehouse_id = @wid", new { variantId, wid });
        var pkg = (await buyer.Get("/api/checkout/pickup-options")).Json["packages"]![0]!;
        Assert.True(pkg["can_pick_up"]!.GetValue<bool>());
        Assert.Equal(wid, pkg["points"]![0]!["warehouse_id"]!.GetValue<string>());
        Assert.Equal("Mon to Sat, 10am to 6pm", pkg["points"]![0]!["hours"]!.GetValue<string>());

        await ApiFactory.DbExecAsync("UPDATE warehouses SET is_active = 0 WHERE id = @wid", new { wid });
        Assert.False((await buyer.Get("/api/checkout/pickup-options")).Json["packages"]![0]!["can_pick_up"]!.GetValue<bool>());
    }
}
