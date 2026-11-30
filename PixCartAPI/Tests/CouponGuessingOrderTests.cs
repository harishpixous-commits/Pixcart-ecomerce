namespace Tests;
/// <summary>Placing the order is the second place a coupon code can be guessed (the quote is the first): wrong codes there count too.</summary>
public class CouponGuessingOrderTests(ApiFactory f) : ApiTest(f)
{
    [Fact]
    public async Task Wrong_coupon_codes_at_place_order_are_limited()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400000995", "guess-shirt", "33GUESS234K1Z");
        var made = await admin.Post("/api/admin/coupons", new { code = "REALCODE2", description = "", kind = "flat", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false });
        Assert.True(made.Status == 201, made.Text);
        var buyer = await LoginPhone("9620000995", "Order Guesser");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Task<Res> Place(string? code) => buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = code });
        for (var i = 0; i < 30; i++)
        {
            var r = await Place($"WRONG{i:D3}");
            Assert.True(r.Status == 400 && r.ErrorCode == "coupon_invalid", r.Text);
        }
        var blocked = await Place("REALCODE2");
        Assert.Equal(429, blocked.Status);   // the right code is refused too, for a while
        var ok = await Place(null);
        Assert.True(ok.Status == 201, ok.Text);   // an order without a typed code still goes through
    }
}
