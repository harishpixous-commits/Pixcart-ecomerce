using System.Text.Json.Nodes;
using BAL.Interface;
using Microsoft.Extensions.DependencyInjection;
namespace Tests;
/// <summary>Store pickup a prepaid pickup that is never collected is refunded once.</summary>
public class StorePickupRefundTests(ApiFactory f) : ApiTest(f)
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

    [Fact]
    public async Task A_prepaid_pickup_never_collected_is_refunded_once_even_with_two_sweeps_at_once()
    {
        var (seller, _, orderId, sub) = await PickupOrder("9400000991", "9620000991", "refund-shirt-a");
        // make it a paid online order (the card step itself is covered elsewhere)
        await ApiFactory.DbExecAsync("UPDATE orders SET payment_method = 'online', payment_status = 'paid' WHERE id = @orderId", new { orderId });
        await ApiFactory.DbExecAsync(
            "INSERT INTO payments(id,order_id,provider,provider_order_id,provider_payment_id,amount_paise,currency,status,method,error,created_at) " +
            "VALUES(@pid,@orderId,'razorpay','order_refund_a','pay_REFUND_A',(SELECT grand_total FROM orders WHERE id=@orderId),'INR','captured','upi','',UTC_TIMESTAMP())", new { pid = Guid.NewGuid(), orderId });
        await seller.Post($"/api/seller/orders/{sub}/confirm");
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sub}/ready-for-pickup")).Status);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET ready_for_pickup_at = UTC_TIMESTAMP(6) - INTERVAL 9 DAY WHERE id = @sub", new { sub });
        async Task<int> Sweep() { using var scope = Factory.Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().CancelUncollectedPickupsAsync(); }
        var done = await Task.WhenAll(Sweep(), Sweep());
        Assert.Equal(1, done.Sum());
        await Sweep();
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM refunds WHERE order_id = @orderId", new { orderId }));
        Assert.Equal(await ApiFactory.DbScalarAsync<long>("SELECT grand_total FROM orders WHERE id = @orderId", new { orderId }),
            await ApiFactory.DbScalarAsync<long>("SELECT amount_paise FROM refunds WHERE order_id = @orderId", new { orderId }));
        Assert.Equal("refunded", await ApiFactory.DbScalarAsync<string>("SELECT payment_status FROM orders WHERE id = @orderId", new { orderId }));
    }
}
