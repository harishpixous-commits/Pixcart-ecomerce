namespace Tests;
/// <summary>One person's order, invoice, address and ticket, or one seller's package and product, are never reachable by another account.</summary>
public class IdorMatrixTests(ApiFactory f) : ApiTest(f)
{
    [Fact]
    public async Task Another_customer_and_another_seller_reach_nothing_of_the_owners()
    {
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000411", "idor-shirt-a");
        await CheckoutRulesTests.ShirtInStock("9400000412", "idor-shirt-b", "33KOVAI1234K2Z");
        var seller = await LoginPhone("9400000411", "Owner Seller");
        var otherSeller = await LoginPhone("9400000412", "Other Seller");
        var owner = await LoginPhone("9620000411", "Owner");
        var other = await LoginPhone("9620000412", "Other");
        var addr = await AddAddress(owner, state: "33");
        await owner.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var r = await owner.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        var oid = r.Json["order"]!["id"]!.GetValue<string>();
        var sub = (await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @oid", new { oid })).ToString();
        var t = await owner.Post("/api/support/tickets", new { category = "delivery", subject = "Late parcel", message = "Where is it?" });
        Assert.True(t.Status == 201, t.ToString());
        var tid = t.Json["id"]!.GetValue<string>();

        var checks = new Dictionary<string, Res>
        {
            ["order"] = await other.Get($"/api/orders/{oid}"),
            ["cancel"] = await other.Post($"/api/orders/{oid}/cancel", new { }),
            ["returnable"] = await other.Get($"/api/orders/{oid}/returnable"),
            ["invoice"] = await other.Get($"/api/invoices/{sub}.pdf"),
            ["fee invoice"] = await other.Get($"/api/orders/{oid}/fee-invoice.pdf"),
            ["ticket"] = await other.Get($"/api/support/tickets/{tid}"),
            ["ticket reply"] = await other.Post($"/api/support/tickets/{tid}/messages", new { body = "hi" }),
            ["ticket close"] = await other.Post($"/api/support/tickets/{tid}/close", new { }),
            ["rating"] = await other.Post($"/api/orders/{oid}/delivery-rating", new { sub_order_id = sub, rating = 1 }),
            ["address edit"] = await other.Put($"/api/addresses/{addr}", new { full_name = "Xavier", phone = "9876500001", line1 = "1 Some Road", city = "Chennai", state_code = "33", pincode = "600028" }),
            ["address delete"] = await other.Delete($"/api/addresses/{addr}"),
            ["seller order"] = await otherSeller.Get($"/api/seller/orders/{sub}"),
            ["seller confirm"] = await otherSeller.Post($"/api/seller/orders/{sub}/confirm", new { }),
            ["seller pack"] = await otherSeller.Post($"/api/seller/orders/{sub}/pack", new { }),
            ["seller ship"] = await otherSeller.Post($"/api/seller/orders/{sub}/ship", new { courier_name = "Delhivery", tracking_number = "TRK123456" }),
            ["seller deliver"] = await otherSeller.Post($"/api/seller/orders/{sub}/deliver", new { }),
            ["seller reject"] = await otherSeller.Post($"/api/seller/orders/{sub}/reject", new { reason = "out_of_stock", note = "no stock here" }),
            ["seller invoice"] = await otherSeller.Get($"/api/seller/orders/{sub}/invoice.pdf"),
            ["seller product"] = await otherSeller.Get($"/api/seller/products/{productId}"),
        };
        var bad = checks.Where(kv => kv.Value.Status is not (403 or 404)).Select(kv => $"{kv.Key}={kv.Value.Status}").ToList();
        Assert.True(bad.Count == 0, string.Join(", ", bad));
        Assert.Equal(200, (await owner.Get($"/api/orders/{oid}")).Status);
        Assert.Equal(200, (await seller.Get($"/api/seller/orders/{sub}")).Status);
        Assert.Equal("placed", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @sub", new { sub }));
    }

    [Fact]
    public async Task Another_seller_cannot_edit_the_first_sellers_warehouse_stock_or_prices()
    {
        var (variantId, _, sellerId) = await CheckoutRulesTests.ShirtInStock("9400000421", "idor-wh-a");
        await CheckoutRulesTests.ShirtInStock("9400000422", "idor-wh-b", "33KOVAI1234K2Z");
        var owner = await LoginPhone("9400000421", "Owner Seller");
        var other = await LoginPhone("9400000422", "Other Seller");
        var wid = await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM warehouses WHERE seller_id = @sellerId LIMIT 1", new { sellerId });
        var before = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @variantId", new { variantId });
        var checks = new Dictionary<string, Res>
        {
            ["warehouse edit"] = await other.Put($"/api/seller/warehouses/{wid}", new { code = "MAIN", name = "Taken over", line1 = "1 Some Road", city = "Chennai", state_code = "33", pincode = "600028", pickup_enabled = true }),
            ["stock movements"] = await other.Get($"/api/seller/inventory/{variantId}/movements"),
            ["variant edit"] = await other.Patch($"/api/seller/variants/{variantId}", new { price_paise = 100 }),
        };
        var bad = checks.Where(kv => kv.Value.Status is not (403 or 404)).Select(kv => $"{kv.Key}={kv.Value.Status}").ToList();
        Assert.True(bad.Count == 0, string.Join(", ", bad));
        Assert.Equal(before, await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @variantId", new { variantId }));
        Assert.NotEqual("Taken over", await ApiFactory.DbScalarAsync<string>("SELECT name FROM warehouses WHERE id = @wid", new { wid }));
        Assert.True((await owner.Get($"/api/seller/inventory/{variantId}/movements")).Status < 400);
    }
}
