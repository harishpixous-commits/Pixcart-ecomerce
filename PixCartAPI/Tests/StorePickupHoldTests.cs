using System.Text.Json.Nodes;
using BAL.Interface;
using Microsoft.Extensions.DependencyInjection;
namespace Tests;
/// <summary>Store pickup: a package waiting at the counter longer than the hold days is cancelled by the system.</summary>
public class StorePickupHoldTests(ApiFactory f) : ApiTest(f)
{
    private Api? _admin;
    private async Task<(Api Seller, Api Buyer, string OrderId, string Sub, Guid Variant, string Wid)> PickupOrder(string ownerPhone, string buyerPhone, string slug)
    {
        var admin = _admin ??= await Admin();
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
        return (owner, buyer, orderId, sub, variantId, wid);
    }

    private async Task<int> Sweep()
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().CancelUncollectedPickupsAsync();
    }

    [Fact]
    public async Task A_pickup_package_not_collected_within_the_hold_days_is_cancelled_with_stock_back()
    {
        var (seller, buyer, order, sub, variant, wid) = await PickupOrder("9400000961", "9620000961", "hold-shirt-a");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup")).Status);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET ready_for_pickup_at = UTC_TIMESTAMP(6) - INTERVAL 8 DAY WHERE id = @sub", new { sub });
        var before = await ApiFactory.DbScalarAsync<int>("SELECT quantity FROM inventory_levels WHERE variant_id = @variant AND warehouse_id = @wid", new { variant, wid });
        Assert.True(await Sweep() >= 1);
        Assert.Equal("cancelled", (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>());
        var after = await ApiFactory.DbScalarAsync<int>("SELECT quantity FROM inventory_levels WHERE variant_id = @variant AND warehouse_id = @wid", new { variant, wid });
        Assert.Equal(before + 1, after);
        var pk = (await buyer.Get($"/api/orders/{order}")).Json["sub_orders"]![0]!;
        Assert.Equal("cancelled", pk["status"]!.GetValue<string>());
        Assert.Equal("", pk["pickup"]!["code"]!.GetValue<string>());
        await Sweep();
        Assert.Equal(after, await ApiFactory.DbScalarAsync<int>("SELECT quantity FROM inventory_levels WHERE variant_id = @variant AND warehouse_id = @wid", new { variant, wid }));   // never twice
    }

    [Fact]
    public async Task A_package_not_yet_ready_is_never_cancelled_by_the_hold()
    {
        var (seller, _, _, sub, _, _) = await PickupOrder("9400000963", "9620000963", "hold-shirt-c");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET created_at = UTC_TIMESTAMP(6) - INTERVAL 30 DAY WHERE id = @sub", new { sub });
        await Sweep();
        Assert.Equal("confirmed", (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_hold_days_setting_decides_when_a_waiting_package_is_cancelled()
    {
        var (seller, _, _, sub, _, _) = await PickupOrder("9400000964", "9620000964", "hold-shirt-d");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup");
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET ready_for_pickup_at = UTC_TIMESTAMP(6) - INTERVAL 3 DAY WHERE id = @sub", new { sub });
        await Sweep();   // the default is 7 days
        Assert.Equal("packed", (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>());
        var admin = _admin ??= await Admin();
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { store_pickup = new { hold_days = 2 } })).Status);
        await Sweep();
        Assert.Equal("cancelled", (await seller.Get($"/api/seller/orders/{sub}")).Json["status"]!.GetValue<string>());
        await admin.Put("/api/admin/growth/settings", new { store_pickup = new { hold_days = 7 } });
    }
}
