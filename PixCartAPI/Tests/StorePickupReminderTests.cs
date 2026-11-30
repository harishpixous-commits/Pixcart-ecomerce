using System.Text.Json.Nodes;
using BAL.Interface;
using Microsoft.Extensions.DependencyInjection;
namespace Tests;
/// <summary>Store pickup: one "collect it soon" note per package, reminder_days before the hold ends (0 = off).</summary>
public class StorePickupReminderTests(ApiFactory f) : ApiTest(f)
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

    private async Task<int> Remind()
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().RemindUncollectedPickupsAsync();
    }

    private async Task<int> Sweep()
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().CancelUncollectedPickupsAsync();
    }

    private static Task Age(string sub, double days) =>
        ApiFactory.DbExecAsync("UPDATE sub_orders SET ready_for_pickup_at = UTC_TIMESTAMP(6) - INTERVAL @secs SECOND WHERE id = @sub", new { sub, secs = (int)(days * 86400) });

    private static Task<long> Notes(string order) => ApiFactory.DbScalarAsync<long>(
        "SELECT COUNT(*) FROM notifications n JOIN orders o ON o.user_id = n.user_id WHERE o.id = @order AND n.event = 'pickup_hold_reminder'", new { order });

    [Fact]
    public async Task The_reminder_goes_out_once_in_the_last_day_and_not_before()
    {
        var (seller, _, order, sub, _, _) = await PickupOrder("9400000965", "9620000965", "remind-shirt-a");
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup");
        await Age(sub, 3);
        Assert.Equal(0, await Remind());   // four days left (hold 7, lead 1): too early
        await Age(sub, 6.5);
        Assert.Equal(1, await Remind());   // inside the last day
        Assert.Equal(0, await Remind());   // never twice
        Assert.Equal(1, await Notes(order));
    }

    [Fact]
    public async Task Reminder_days_zero_switches_it_off_and_a_package_past_the_hold_gets_no_note()
    {
        var (seller, _, order, sub, _, _) = await PickupOrder("9400000966", "9620000966", "remind-shirt-b");
        var admin = _admin!;
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup");
        await Age(sub, 6.5);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { store_pickup = new { reminder_days = 0 } })).Status);
        Assert.Equal(0, await Remind());
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { store_pickup = new { reminder_days = 1 } })).Status);
        await Age(sub, 8);
        Assert.Equal(0, await Remind());   // already past the hold: the cancel sweep handles it
        Assert.True(await Sweep() >= 1);
        Assert.Equal(0, await Notes(order));
    }
}
