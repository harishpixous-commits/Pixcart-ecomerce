using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BAL;
using BAL.Interface;
using DAL;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Model.Constants;
using Model.DomainModel;
using Utils;
using Utils.Interface;

namespace Tests;

/// <summary>Checkout and order rules: a business buyer's GSTIN, save for later at the limit, a deleted address in the
/// quote, cancelling what can no longer be cancelled, and the unpaid-order expiry recording every successful attempt.</summary>
public class CheckoutRulesTests(ApiFactory f) : ApiTest(f)
{
    private static DateTime Now => DateTimeFunctions.UtcNow();

    /// <summary>An approved Tamil Nadu seller with a warehouse and one live shirt in stock.</summary>
    internal static async Task<(Guid VariantId, Guid ProductId, Guid SellerId)> ShirtInStock(string ownerPhone, string slug, string gstinBase = "33KOVAI1234K1Z")
    {
        var category = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO categories (id, parent_id, name, slug, image_url, commission_bps, default_gst_bps, position, is_active, required_details, " +
            "return_window_days, min_return_window_days, created_at, updated_at) VALUES (@category, NULL, 'Shirts', @slug, '', 1000, 500, 0, 1, CAST('[]' AS JSON), 7, 0, @now, @now)",
            new { category, slug = "cat-" + slug, now = Now });
        var ownerId = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO users (id, phone, email, name, is_admin, is_active, admin_role, totp_enabled, marketing_opt_in, ui_prefs, created_at, updated_at) " +
            "VALUES (@ownerId, @ownerPhone, NULL, 'Kovai Owner', 0, 1, '', 0, 0, CAST('{}' AS JSON), @now, @now)", new { ownerId, ownerPhone, now = Now });
        var sellerId = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO sellers (id, user_id, status, display_name, slug, description, legal_name, business_type, gstin, pan_last4, contact_email, contact_phone, " +
            "pickup_line1, pickup_line2, pickup_city, pickup_state_code, pickup_pincode, bank_holder_name, bank_account_last4, bank_ifsc, grievance_name, grievance_email, " +
            "grievance_phone, rejection_reason, submitted_at, approved_at, razorpay_account_id, dispatch_days, dispatch_cutoff, holiday_mode, created_at, updated_at) " +
            "VALUES (@sellerId, @ownerId, 'approved', 'Kovai Weaves', @slug, 'Quality goods', 'Kovai Weaves Traders', 'proprietorship', @gstin, '234K', 'kovai@example.com', " +
            "@ownerPhone, '12 Market Road', '', 'Coimbatore', '33', '641001', 'Kovai Weaves Traders', '9012', 'HDFC0001234', 'Ravi Kumar', 'grievance@example.com', " +
            "@ownerPhone, '', @now, @now, '', 2, '', 0, @now, @now)", new { sellerId, ownerId, ownerPhone, slug = "seller-" + slug, gstin = Gstin(gstinBase), now = Now });
        var warehouseId = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO warehouses (id, seller_id, code, name, line1, line2, city, state_code, pincode, contact_name, contact_phone, gstin, is_default, is_active, " +
            "shiprocket_pickup_name, created_at, updated_at) VALUES (@warehouseId, @sellerId, 'MAIN', 'Main warehouse', '12 Market Road', '', 'Coimbatore', '33', '641001', 'Ravi', " +
            "@ownerPhone, '', 1, 1, '', @now, @now)", new { warehouseId, sellerId, ownerPhone, now = Now });
        var productId = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO products (id, seller_id, category_id, title, slug, brand, description, highlights, specs, hsn_code, gst_bps, country_of_origin, " +
            "return_window_days, status, rejection_reason, submitted_at, approved_at, price_from, mrp_from, in_stock, rating_avg, rating_count, sold_count, details, " +
            "created_at, updated_at) VALUES (@productId, @sellerId, @category, 'Handloom Cotton Shirt', @slug, 'Kovai', " +
            "'A well made handloom shirt with great materials and finish.', CAST('[\"Handloom\"]' AS JSON), CAST('{\"Material\": \"Cotton\"}' AS JSON), '6205', 500, " +
            "'India', 7, 'approved', '', @now, @now, 0, 0, 0, 0, 0, 0, CAST('{}' AS JSON), @now, @now)", new { productId, sellerId, category, slug, now = Now });
        var variantId = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO variants (id, product_id, seller_id, sku, options, mrp_paise, price_paise, stock, weight_grams, net_qty, is_active, created_at, updated_at) " +
            "VALUES (@variantId, @productId, @sellerId, 'HL-1', CAST('{}' AS JSON), 200000, 100000, 10, 500, NULL, 1, @now, @now)",
            new { variantId, productId, sellerId, now = Now });
        await ApiFactory.DbExecAsync("INSERT INTO inventory_levels (variant_id, warehouse_id, quantity, updated_at) VALUES (@variantId, @warehouseId, 10, @now)",
            new { variantId, warehouseId, now = Now });
        await ApiFactory.DbExecAsync("INSERT INTO product_images (id, product_id, url, position) VALUES (@id, @productId, '/media/products/shirt.webp', 0)",
            new { id = Guid.NewGuid(), productId });
        return (variantId, productId, sellerId);
    }

    private async Task Refresh(Guid productId)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICatalogBAL>().RefreshProductAggregatesAsync(productId);
    }

    private static string Gstin(string first14) => first14 + IndianStates.GstinCheckChar(first14);

    private static object Order(string addr, string gstin = "", string business = "") => new
    {
        address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), buyer_gstin = gstin, buyer_business = business,
    };

    [Fact]
    public async Task Points_become_a_single_use_coupon_and_come_back_if_unused()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000301", "points-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000301", "Points Buyer");
        var addr = await AddAddress(buyer, state: "33");
        Assert.Equal("loyalty_off", (await buyer.Post("/api/loyalty/redeem", new { points = 100 })).ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, min_redeem_points = 100, max_redeem_percent = 50, point_value_paise = 100 } })).Status);
        Assert.Equal(200, (await admin.Post("/api/admin/growth/loyalty/adjust", new { user_id = buyer.Id, points = 300, note = "Goodwill" })).Status);
        Assert.Equal("below_minimum", (await buyer.Post("/api/loyalty/redeem", new { points = 50 })).ErrorCode);
        Assert.Equal("balance_too_low", (await buyer.Post("/api/loyalty/redeem", new { points = 400 })).ErrorCode);
        var red = await buyer.Post("/api/loyalty/redeem", new { points = 100 });
        Assert.True(red.Status == 200, red.ToString());
        var code = red.Json["code"]!.GetValue<string>();
        Assert.Equal(10000, red.Json["discount_paise"]!.GetValue<long>()); Assert.Equal(200, red.Json["balance"]!.GetValue<long>()); Assert.Equal(20000, red.Json["min_order_paise"]!.GetValue<long>());
        Assert.Equal(200, (await buyer.Get("/api/loyalty")).Json["balance"]!.GetValue<long>());

        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = code });
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal(10000, r.Json["order"]!["discount_total"]!.GetValue<long>());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = code });
        Assert.Equal(400, r.Status);   // single use

        var second = (await buyer.Post("/api/loyalty/redeem", new { points = 100 })).Json["code"]!.GetValue<string>();
        Assert.Equal(100, (await buyer.Get("/api/loyalty")).Json["balance"]!.GetValue<long>());
        await ApiFactory.DbExecAsync("UPDATE coupons SET ends_at = @past WHERE code = @second", new { past = Now.AddDays(-1), second });
        Assert.Equal(200, (await buyer.Get("/api/loyalty")).Json["balance"]!.GetValue<long>());
        Assert.Equal(200, (await buyer.Get("/api/loyalty")).Json["balance"]!.GetValue<long>());   // only once
    }

    [Fact]
    public async Task A_minimum_order_quantity_lifts_the_cart_and_checkout_accepts_it()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000411", "moq-shirt");
        await ApiFactory.DbExecAsync("UPDATE products SET details = CAST('{\"min_qty\": 3}' AS JSON) WHERE id = @productId", new { productId });
        await Refresh(productId);
        var buyer = await LoginPhone("9620000411", "Moq Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True(r.Status == 200, r.ToString());
        Assert.Contains("minimum order for this item is 3", r.Json["notice"]!.GetValue<string>());
        var line = r.Json["groups"]![0]!["lines"]![0]!;
        Assert.Equal(3, line["qty"]!.GetValue<int>()); Assert.Equal(3, line["min_qty"]!.GetValue<int>());
        line = (await buyer.Put("/api/cart/items", new { variant_id = variantId, qty = 2 })).Json["groups"]![0]!["lines"]![0]!;
        Assert.Equal(3, line["qty"]!.GetValue<int>());
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
    }

    [Fact]
    public async Task Staff_tags_on_an_order_are_saved_filtered_and_private()
    {
        var (variantId, _, _) = await ShirtInStock("9400000414", "order-tag-shirt", "33ORDTG1234K1Z");
        var buyer = await LoginPhone("9620000414", "Tag Order Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = (await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") })).Json["order"]!;
        var id = o["id"]!.GetValue<string>(); var number = o["number"]!.GetValue<string>();
        var admin = await Admin();
        var r = await admin.Put($"/api/admin/orders/{id}/tags", new { tags = new[] { "  Fraud check ", "Gift", "fraud check", "Gift", "" } });
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal(new[] { "Fraud check", "Gift", "fraud check" }, r.Json["staff_tags"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
        Assert.Equal(3, (await admin.Get($"/api/admin/orders/{id}")).Json["staff_tags"]!.AsArray().Count);
        var list = (await admin.Get("/api/admin/orders?tag=GIFT")).Json;
        Assert.Equal(number, list["items"]![0]!["number"]!.GetValue<string>()); Assert.Equal("Gift", list["items"]![0]!["staff_tags"]![1]!.GetValue<string>());
        Assert.Equal(0, (await admin.Get("/api/admin/orders?tag=nothing")).Json["total"]!.GetValue<int>());
        Assert.Equal(1, (await admin.Get("/api/admin/orders?q=fraud")).Json["total"]!.GetValue<int>());   // the search box finds tags
        Assert.Equal(422, (await admin.Put($"/api/admin/orders/{id}/tags", new { tags = Enumerable.Range(0, 11).Select(i => i.ToString()).ToArray() })).Status);
        Assert.DoesNotContain("Fraud", (await buyer.Get($"/api/orders/{id}")).ToString());
        Assert.Equal(403, (await buyer.Put($"/api/admin/orders/{id}/tags", new { tags = new[] { "x" } })).Status);
        Assert.Empty((await admin.Put($"/api/admin/orders/{id}/tags", new { tags = Array.Empty<string>() })).Json["staff_tags"]!.AsArray());
    }

    [Fact]
    public async Task Collections_are_hand_picked_or_by_rules_and_shown_by_link_name()
    {
        var (_, productId, _) = await ShirtInStock("9400000415", "collection-shirt", "33COLLN1234K1Z");
        await Refresh(productId);
        var shirtSlug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @productId", new { productId });
        var admin = await Admin();
        var r = await admin.Post("/api/admin/collections", new { title = "Gifts for him", product_slugs = new[] { shirtSlug, "no-such-product" } });
        Assert.Equal(400, r.Status); Assert.Equal("product_not_found", r.ErrorCode);
        Assert.Equal(422, (await admin.Post("/api/admin/collections", new { title = "Empty one" })).Status);   // nothing to pick by
        r = await admin.Post("/api/admin/collections", new { title = "Gifts for him", description = "Shirts and more", product_slugs = new[] { shirtSlug } });
        Assert.True(r.Status == 201, r.ToString());
        var col = r.Json; Assert.Equal("gifts-for-him", col["slug"]!.GetValue<string>()); Assert.Equal(shirtSlug, col["product_slugs"]![0]!.GetValue<string>());
        var visitor = Factory.CreateClient();
        var page = (await visitor.GetFromJsonAsync<JsonObject>("/api/catalog/collections/gifts-for-him"))!;
        Assert.Equal("Gifts for him", page["title"]!.GetValue<string>()); Assert.Equal(shirtSlug, page["products"]![0]!["slug"]!.GetValue<string>());
        Assert.Equal("gifts-for-him", (await visitor.GetFromJsonAsync<JsonObject>("/api/catalog/collections"))!["items"]![0]!["slug"]!.GetValue<string>());
        Assert.Contains("/collections/gifts-for-him</loc>", await (await visitor.GetAsync("/api/seo/sitemap.xml")).Content.ReadAsStringAsync());
        // a home page row can show a collection; it needs one chosen, and disappears once the collection is hidden
        Assert.Equal(400, (await admin.Post("/api/admin/storefront/sections", new { kind = "products", title = "Picked", config = new { source = "collection" } })).Status);
        var rowRes = await admin.Post("/api/admin/storefront/sections", new { kind = "products", title = "Gifts row", config = new { source = "collection", collection_slug = "gifts-for-him" } });
        Assert.Equal(201, rowRes.Status); var rowId = rowRes.Json["id"]!.GetValue<string>();
        JsonNode? HomeRow(JsonObject home) => home["sections"]!.AsArray().FirstOrDefault(x => x!["id"]!.GetValue<string>() == rowId);
        var rowNow = HomeRow((await visitor.GetFromJsonAsync<JsonObject>("/api/home"))!);
        Assert.Equal(shirtSlug, rowNow!["products"]![0]!["slug"]!.GetValue<string>());
        var c2 = (await admin.Post("/api/admin/collections", new { title = "Gifts for him", min_price_paise = 1, max_price_paise = 100000000 })).Json;
        Assert.Equal("gifts-for-him-2", c2["slug"]!.GetValue<string>());
        var byRule = (await visitor.GetFromJsonAsync<JsonObject>("/api/catalog/collections/gifts-for-him-2"))!;
        Assert.Contains(byRule["products"]!.AsArray(), p => p!["slug"]!.GetValue<string>() == shirtSlug);
        var dear = (await admin.Put($"/api/admin/collections/{c2["id"]!.GetValue<string>()}", new { title = "Too dear", min_price_paise = 99000000 })).Json;
        Assert.Empty((await visitor.GetFromJsonAsync<JsonObject>($"/api/catalog/collections/{dear["slug"]!.GetValue<string>()}"))!["products"]!.AsArray());
        Assert.Equal(422, (await admin.Put($"/api/admin/collections/{c2["id"]!.GetValue<string>()}", new { title = "Bad", min_price_paise = 5, max_price_paise = 1 })).Status);
        await admin.Put($"/api/admin/collections/{col["id"]!.GetValue<string>()}", new { title = "Gifts for him", product_slugs = new[] { shirtSlug }, is_active = false });
        Assert.Equal(404, (int)(await visitor.GetAsync("/api/catalog/collections/gifts-for-him")).StatusCode);
        Assert.DoesNotContain("/collections/gifts-for-him</loc>", await (await visitor.GetAsync("/api/seo/sitemap.xml")).Content.ReadAsStringAsync());
        Assert.Null(HomeRow((await visitor.GetFromJsonAsync<JsonObject>("/api/home"))!));   // an empty row is left out
        Assert.Equal(200, (await admin.Delete($"/api/admin/collections/{col["id"]!.GetValue<string>()}")).Status);
        Assert.Single((await admin.Get("/api/admin/collections")).Json["items"]!.AsArray());
        var buyer = await LoginPhone("9620000415", "Collection Buyer");
        Assert.Equal(403, (await buyer.Post("/api/admin/collections", new { title = "Nope nope", brand = "X" })).Status);
    }

    [Fact]
    public async Task A_preorder_date_shows_on_the_cart_line_until_it_passes()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000412", "preorder-shirt");
        var ahead = DateTime.UtcNow.AddDays(20).ToString("yyyy-MM-dd");
        await ApiFactory.DbExecAsync("UPDATE products SET details = CAST(@d AS JSON) WHERE id = @productId", new { d = "{\"ships_on\": \"" + ahead + "\"}", productId });
        await Refresh(productId);
        var buyer = await LoginPhone("9620000412", "Preorder Buyer");
        var r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal(ahead, r.Json["groups"]![0]!["lines"]![0]!["ships_on"]!.GetValue<string>());
        await ApiFactory.DbExecAsync("UPDATE products SET details = CAST('{\"ships_on\": \"2020-01-01\"}' AS JSON) WHERE id = @productId", new { productId });
        await Refresh(productId);
        Assert.Equal("", (await buyer.Get("/api/cart")).Json["groups"]![0]!["lines"]![0]!["ships_on"]!.GetValue<string>());
    }

    [Fact]
    public async Task Abandoned_cart_reminders_follow_the_settings_and_stop_after_an_order()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000401", "cart-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000401", "Cart Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var uid = Guid.Parse(buyer.Id);
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        var notify = scope.ServiceProvider.GetRequiredService<ICatalogNotifyBAL>();
        Task Age(int hours) => ApiFactory.DbExecAsync("UPDATE cart_items SET updated_at = @t WHERE user_id = @uid", new { t = Now.AddHours(-hours), uid });
        Task<int> Run() => CartReminders.SendDueAsync(db, notify);
        async Task<long> Count() => await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE user_id = @uid AND event = 'abandoned_cart'", new { uid });

        await Age(30);
        Assert.Equal(0, await Run());   // off by default
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { abandoned_cart = new { enabled = true, min_cart_paise = 100, offer_coupon = "COMEBACK" } })).Status);
        Assert.Equal(0, await Run());   // not opted in to marketing messages
        await ApiFactory.DbExecAsync("UPDATE users SET marketing_opt_in = 1 WHERE id = @uid", new { uid });
        await Age(1);
        Assert.Equal(0, await Run());   // too fresh
        await Age(5);
        Assert.Equal(1, await Run()); Assert.Equal(0, await Run());   // stage 1 once
        Assert.True(await Count() >= 1);
        var body = await db.ExecuteScalarAsync<string>("SELECT body FROM notifications WHERE user_id = @uid AND event = 'abandoned_cart' LIMIT 1", new { uid });
        Assert.Contains("COMEBACK", body);
        await Age(30);
        Assert.Equal(1, await Run()); Assert.Equal(0, await Run());   // stage 2 after 24 hours, no third (max_reminders 2)
        // an order after the last change ends it
        await Age(40);
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        await Age(1);
        Assert.Equal(0, await Run());
        var log = (await admin.Get("/api/admin/growth/cart-reminders")).Json;
        Assert.True(log["enabled"]!.GetValue<bool>()); Assert.Equal(2, log["sent_30d"]!.GetValue<long>());
        Assert.Equal(2, log["items"]![0]!["stage"]!.GetValue<int>()); Assert.Equal(1, log["items"]![1]!["stage"]!.GetValue<int>());
        Assert.True(log["items"]![0]!["ordered_after"]!.GetValue<bool>()); Assert.Equal(2, log["ordered_after"]!.GetValue<int>());
    }

    [Fact]
    public async Task Gift_cards_are_issued_by_staff_and_redeemed_into_a_coupon()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000501", "gift-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000501", "Gift Buyer");
        var addr = await AddAddress(buyer, state: "33");
        Assert.Equal("gift_cards_off", (await admin.Post("/api/admin/growth/gift-cards", new { amount_paise = 20000 })).ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { gift_cards = new { enabled = true, min_paise = 10000, max_paise = 100000 } })).Status);
        Assert.Equal("invalid_amount", (await admin.Post("/api/admin/growth/gift-cards", new { amount_paise = 500000 })).ErrorCode);
        Assert.Equal(403, (await buyer.Post("/api/admin/growth/gift-cards", new { amount_paise = 20000 })).Status);
        var made = await admin.Post("/api/admin/growth/gift-cards", new { amount_paise = 20000, note = "Diwali" });
        Assert.True(made.Status == 200, made.ToString());
        var card = made.Json["items"]![0]!; var code = card["code"]!.GetValue<string>(); var id = card["id"]!.GetValue<string>();
        Assert.Equal("invalid_code", (await buyer.Post("/api/gift-cards/balance", new { code = "GCNOPE" })).ErrorCode);
        Assert.Equal(20000, (await buyer.Post("/api/gift-cards/balance", new { code = code.ToLowerInvariant() })).Json["balance_paise"]!.GetValue<int>());
        Assert.Equal("balance_too_low", (await buyer.Post("/api/gift-cards/redeem", new { code, amount_paise = 30000 })).ErrorCode);
        var r = await buyer.Post("/api/gift-cards/redeem", new { code, amount_paise = 12000 });
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal(8000, r.Json["card_balance_paise"]!.GetValue<int>());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = r.Json["code"]!.GetValue<string>() });
        Assert.True(o.Status == 201, o.ToString());
        Assert.Equal(12000, o.Json["order"]!["discount_total"]!.GetValue<long>());
        var r2 = await buyer.Post("/api/gift-cards/redeem", new { code });
        Assert.Equal(8000, r2.Json["discount_paise"]!.GetValue<int>()); Assert.Equal(0, r2.Json["card_balance_paise"]!.GetValue<int>());
        await ApiFactory.DbExecAsync("UPDATE coupons SET ends_at = @past WHERE code = @c", new { past = Now.AddDays(-1), c = r2.Json["code"]!.GetValue<string>() });
        Assert.Equal(8000, (await buyer.Post("/api/gift-cards/balance", new { code })).Json["balance_paise"]!.GetValue<int>());
        Assert.Equal(8000, (await buyer.Post("/api/gift-cards/balance", new { code })).Json["balance_paise"]!.GetValue<int>());   // only once
        Assert.Equal("void", (await admin.Post($"/api/admin/growth/gift-cards/{id}/void", new { })).Json["status"]!.GetValue<string>());
        Assert.Equal("card_unavailable", (await buyer.Post("/api/gift-cards/redeem", new { code })).ErrorCode);
        Assert.Single((await admin.Get("/api/admin/growth/gift-cards")).Json["items"]!.AsArray());
    }

    [Fact]
    public async Task A_wrong_gstin_is_refused_with_its_reason_and_a_right_one_is_kept()
    {
        var admin = await Admin();
        var r = await admin.Put("/api/admin/checkout", new { fees = new { gstin_enabled = true } });
        Assert.True(r.Status == 200, r.ToString());
        var (variantId, productId, _) = await ShirtInStock("9400000201", "gstin-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000201", "Meena");
        var addr = await AddAddress(buyer, state: "33");
        r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True(r.Status is 200 or 201, r.ToString());

        var good = Gstin("33ABCDE1234F1Z");
        var wrongDigit = good[..14] + (good[14] == 'A' ? 'B' : 'A');
        r = await buyer.Post("/api/orders", Order(addr, wrongDigit, "Meena Traders"));
        Assert.True(r.Status == 400 && r.ErrorCode == "invalid_gstin", r.ToString());
        Assert.Equal("GSTIN check digit does not match; please re-check the number", r.Json["error"]!["message"]!.GetValue<string>());
        Assert.Equal("Invalid", r.Json["error"]!["fields"]!["buyer_gstin"]!.GetValue<string>());

        r = await buyer.Post("/api/orders", Order(addr, "NOT-A-GSTIN", "Meena Traders"));
        Assert.True(r.Status == 400 && r.ErrorCode == "invalid_gstin", r.ToString());
        Assert.Equal("Enter a valid 15-character GSTIN", r.Json["error"]!["message"]!.GetValue<string>());

        r = await buyer.Post("/api/orders", Order(addr, good, "!"));  // the business name is checked the same way
        Assert.True(r.Status == 400 && r.ErrorCode == "invalid_gstin", r.ToString());

        r = await buyer.Post("/api/orders", Order(addr, good, "Meena Traders"));
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal(good, r.Json["order"]!["buyer_gstin"]!.GetValue<string>());
        Assert.Equal("Meena Traders", r.Json["order"]!["buyer_business"]!.GetValue<string>());
    }

    [Fact]
    public async Task Save_for_later_at_the_limit_keeps_the_cart_line()
    {
        var (variantId, productId, sellerId) = await ShirtInStock("9400000202", "saved-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000202", "Meena");
        var r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True(r.Status is 200 or 201, r.ToString());
        // the saved list is already full (other sizes of the same shirt)
        await ApiFactory.DbExecAsync(
            "INSERT INTO variants (id, product_id, seller_id, sku, options, mrp_paise, price_paise, stock, weight_grams, net_qty, is_active, created_at, updated_at) " +
            "WITH RECURSIVE n (i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < @max) " +
            "SELECT UUID(), @productId, @sellerId, CONCAT('SV-', i), CAST('{}' AS JSON), 200000, 100000, 1, 500, NULL, 1, @now, @now FROM n",
            new { productId, sellerId, max = CartBAL.MaxSaved, now = Now });
        await ApiFactory.DbExecAsync("INSERT INTO saved_items (user_id, variant_id, created_at) SELECT @userId, id, @now FROM variants WHERE product_id = @productId AND sku LIKE 'SV-%'",
            new { userId = buyer.Id, productId, now = Now });

        r = await buyer.Post($"/api/cart/items/{variantId}/save-for-later");
        Assert.True(r.Status == 400 && r.ErrorCode == "saved_full", r.ToString());
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM cart_items WHERE user_id = @userId AND variant_id = @variantId",
            new { userId = buyer.Id, variantId }));
        Assert.Equal(CartBAL.MaxSaved, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM saved_items WHERE user_id = @userId", new { userId = buyer.Id }));

        // with room again, the line moves from the cart to the saved list
        await ApiFactory.DbExecAsync("DELETE FROM saved_items WHERE user_id = @userId LIMIT 1", new { userId = buyer.Id });
        r = await buyer.Post($"/api/cart/items/{variantId}/save-for-later");
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM cart_items WHERE user_id = @userId", new { userId = buyer.Id }));
    }

    [Fact]
    public async Task The_quote_refuses_a_deleted_address_and_a_shipped_order_cannot_be_cancelled()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000203", "quote-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000203", "Meena");
        var addr = await AddAddress(buyer, state: "33");
        var gone = await AddAddress(buyer, state: "33", pincode: "600017");
        var r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True(r.Status is 200 or 201, r.ToString());

        Assert.Equal(200, (await buyer.Post("/api/checkout/quote", new { address_id = gone, payment_method = "cod" })).Status);
        Assert.Equal(200, (await buyer.Delete($"/api/addresses/{gone}")).Status);
        r = await buyer.Post("/api/checkout/quote", new { address_id = gone, payment_method = "cod" });
        Assert.True(r.Status == 404 && r.ErrorCode == "not_found", r.ToString());

        r = await buyer.Post("/api/orders", Order(addr));
        Assert.True(r.Status == 201, r.ToString());
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'shipped' WHERE order_id = @orderId", new { orderId });
        r = await buyer.Post($"/api/orders/{orderId}/cancel", new { reason = "Changed my mind" });
        Assert.True(r.Status == 400 && r.ErrorCode == "not_cancellable", r.ToString());
        Assert.Equal("This order can no longer be cancelled. You can return it after delivery.", r.Json["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_same_order_submitted_three_times_at_once_is_placed_once()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000205", "twice-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000205", "Meena");
        var addr = await AddAddress(buyer, state: "33");
        var r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True(r.Status is 200 or 201, r.ToString());
        var body = new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") };
        var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => buyer.Post("/api/orders", body)));
        Assert.All(answers, a => Assert.True(a.Status == 201, a.ToString()));
        Assert.Single(answers.Select(a => a.Json["order"]!["id"]!.GetValue<string>()).Distinct());
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM orders WHERE user_id = @id", new { id = buyer.Id }));
        Assert.Equal(9, await ApiFactory.DbScalarAsync<int>("SELECT quantity FROM inventory_levels WHERE variant_id = @variantId", new { variantId }));
    }

    /// <summary>Razorpay as the expiry job sees it: two successful attempts for one order (a duplicate UPI payment).</summary>
    private sealed class TwoAttempts : IRazorpayBAL
    {
        private static JsonObject Payment(string id) =>
            new() { ["id"] = id, ["order_id"] = "order_SYNTH_EXPIRY", ["status"] = "captured", ["method"] = "upi", ["amount"] = 10000L, ["created_at"] = 1L };
        public Task<bool> OnlinePaymentsAsync() => Task.FromResult(true);
        public Task<JsonObject> CreateOrderAsync(long a, string r, IReadOnlyDictionary<string, string> n, string c = "INR") => throw new InvalidOperationException("not expected");
        public Task<JsonObject> CreateCustomerAsync(string n, string c, string e) => throw new InvalidOperationException("not expected");
        public Task<JsonObject> FetchPaymentAsync(string id) => Task.FromResult(Payment(id));
        public Task<IReadOnlyList<JsonObject>> OrderPaymentsAsync(string id) =>
            Task.FromResult<IReadOnlyList<JsonObject>>(id == "order_SYNTH_EXPIRY" ? [Payment("pay_SYNTH_FIRST"), Payment("pay_SYNTH_SECOND")] : []);
        public Task<JsonObject> CapturePaymentAsync(string id, long amount, string currency = "INR") => Task.FromResult(Payment(id));
        public Task<JsonObject> RefundPaymentAsync(string p, long a, string r, IReadOnlyDictionary<string, string> n) => throw new InvalidOperationException("the refund worker stays off");
        public Task<bool> VerifyPaymentSignatureAsync(string a, string b, string c) => throw new InvalidOperationException("not expected");
        public Task<bool> VerifyWebhookSignatureAsync(byte[] b, string s) => throw new InvalidOperationException("not expected");
    }

    private sealed class Queue : IRefundQueue { public List<Guid> Ids = []; public void Enqueue(IEnumerable<Guid> ids) => Ids.AddRange(ids); }

    [Fact]
    public async Task The_expiry_job_records_every_successful_attempt_and_refunds_the_duplicate()
    {
        var buyer = await LoginPhone("9620000204", "Meena");
        var oid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
            var orders = scope.ServiceProvider.GetRequiredService<OrdersDAL>();
            await using var tx = await db.BeginAsync();
            await orders.InsertOrderAsync(new()
            {
                Id = oid, Number = "SYNTH-EXPIRY", UserId = Guid.Parse(buyer.Id), Status = "pending_payment", PaymentMethod = "online", PaymentStatus = "pending",
                ShipTo = "{}", ItemsTotal = 10000, GrandTotal = 10000, Currency = "INR", FxRate = 1, Fees = "[]", IdempotencyKey = Guid.NewGuid().ToString(),
                PaymentExpiresAt = Now.AddMinutes(-1), CreatedAt = Now, UpdatedAt = Now,
            }, tx);
            await tx.ExecuteAsync("INSERT INTO payments (id, order_id, provider, provider_order_id, amount_paise, currency, status, method, error) " +
                                  "VALUES (@pid, @oid, 'razorpay', 'order_SYNTH_EXPIRY', 10000, 'INR', 'created', '', '')", new { pid, oid });
            await tx.CommitAsync();
        }
        var queue = new Queue();
        using var isolated = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IRazorpayBAL>();
            s.AddSingleton<IRazorpayBAL>(new TwoAttempts());
            foreach (var d in s.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(API.Infrastructure.RefundWorker)).ToList()) s.Remove(d);
            s.RemoveAll<IRefundQueue>();
            s.AddSingleton<IRefundQueue>(queue);
        }));
        await using (var scope = isolated.Services.CreateAsyncScope())
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().ExpireUnpaidOrdersAsync());

        Assert.Equal("paid", await ApiFactory.DbScalarAsync<string>("SELECT payment_status FROM orders WHERE id = @oid", new { oid }));
        Assert.Equal("pay_SYNTH_FIRST", await ApiFactory.DbScalarAsync<string>("SELECT provider_payment_id FROM payments WHERE id = @pid", new { pid }));
        Assert.Equal("captured", await ApiFactory.DbScalarAsync<string>("SELECT status FROM payments WHERE id = @pid", new { pid }));
        var refunds = await ApiFactory.DbQueryAsync<RefundRow>(
            "SELECT provider_payment_id AS ProviderPaymentId, amount_paise AS AmountPaise, reason AS Reason FROM refunds WHERE order_id = @oid", new { oid });
        var refund = Assert.Single(refunds);
        Assert.Equal(new RefundRow { ProviderPaymentId = "pay_SYNTH_SECOND", AmountPaise = 10000, Reason = "Duplicate payment" }, refund);
    }

    private sealed class NotPaidGateway : IPaymentGatewayBAL
    {
        public List<string> Checked = [];
        public Task<JsonObject> CheckAsync(PaymentModel payment, IUnitOfWork uow, Func<PaymentModel, string, string, long, IUnitOfWork, Task<string>> markPaid)
        {
            Checked.Add(payment.ProviderOrderId);
            return Task.FromResult(new JsonObject { ["result"] = "not_paid", ["attempts"] = new JsonArray(), ["waiting"] = false, ["reason"] = "" });
        }
        public Task<PaymentModel> StartAsync(OrderModel o, UserModel u, long a, long? c, string cc, IUnitOfWork uow, string? p = null, string? af = null) => throw new InvalidOperationException();
        public Task<JsonArray> AlternativesAsync(string c, string cur) => throw new InvalidOperationException();
        public Task<List<string>> EligibleAsync(string c) => throw new InvalidOperationException();
        public Task<JsonObject> PayloadAsync(OrderModel o, PaymentModel p, UserModel u, string b) => throw new InvalidOperationException();
        public Task<GatewayRefund> RefundAsync(PaymentModel p, string pp, long c, string r, string n) => throw new InvalidOperationException();
        public Task<PaymentGateway> AdapterAsync(string code) => throw new InvalidOperationException();
        public Task<JsonObject> GatewaysAsync(UserModel a) => throw new InvalidOperationException();
        public Task<JsonObject> UpdateRoutingAsync(UserModel a, JsonObject b) => throw new InvalidOperationException();
        public Task<JsonObject> TestAsync(UserModel a, string c) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task The_expiry_job_asks_the_gateway_that_took_the_payment_not_Razorpay()
    {
        var buyer = await LoginPhone("9620000205", "Ravi");
        var oid = Guid.NewGuid();
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
            var orders = scope.ServiceProvider.GetRequiredService<OrdersDAL>();
            await using var tx = await db.BeginAsync();
            await orders.InsertOrderAsync(new()
            {
                Id = oid, Number = "SYNTH-EXPIRY-CF", UserId = Guid.Parse(buyer.Id), Status = "pending_payment", PaymentMethod = "online", PaymentStatus = "pending",
                ShipTo = "{}", ItemsTotal = 10000, GrandTotal = 10000, Currency = "INR", FxRate = 1, Fees = "[]", IdempotencyKey = Guid.NewGuid().ToString(),
                PaymentExpiresAt = Now.AddMinutes(-1), CreatedAt = Now, UpdatedAt = Now,
            }, tx);
            await tx.ExecuteAsync("INSERT INTO payments (id, order_id, provider, provider_order_id, amount_paise, currency, status, method, error) " +
                                  "VALUES (@pid, @oid, 'cashfree', 'cf_SYNTH_EXPIRY', 10000, 'INR', 'created', '', '')", new { pid = Guid.NewGuid(), oid });
            await tx.CommitAsync();
        }
        var fake = new NotPaidGateway();
        using var isolated = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IPaymentGatewayBAL>();
            s.AddSingleton<IPaymentGatewayBAL>(fake);
        }));
        await using (var scope = isolated.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().ExpireUnpaidOrdersAsync() >= 1);
        Assert.Contains("cf_SYNTH_EXPIRY", fake.Checked);
    }

    [Fact]
    public async Task Razorpayx_payout_events_mark_payouts_paid_or_failed()
    {
        var admin = await Admin();
        var r = await admin.Put("/api/admin/integrations/razorpayx", new { values = new { account_number = "1234567890", webhook_secret = "xsecret" }, password = AdminPassword });
        Assert.True(r.Status == 200, r.ToString());
        var (_, _, sellerId) = await ShirtInStock("9400000206", "payout-shirt");
        var paid = Guid.NewGuid();
        var failed = Guid.NewGuid();
        foreach (var (id, number, pout) in new[] { (paid, "PO-SYNTH-1", "pout_SYNTH_1"), (failed, "PO-SYNTH-2", "pout_SYNTH_2") })
            await ApiFactory.DbExecAsync(
                "INSERT INTO payouts (number, seller_id, amount, status, mode, utr, provider_payout_id, failure_reason, bank_snapshot, paid_at, id, created_at, updated_at) " +
                "VALUES (@number, @sellerId, 150000, 'processing', 'razorpayx', '', @pout, '', CAST('{\"account_last4\": \"9012\"}' AS JSON), NULL, @id, @now, @now)",
                new { number, sellerId, pout, id, now = Now });
        async Task<int> Send(string evt, string pout, string extra, string eventId)
        {
            var raw = "{\"event\":\"" + evt + "\",\"payload\":{\"payout\":{\"entity\":{\"id\":\"" + pout + "\"" + extra + "}}}}";
            var sig = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes("xsecret"), System.Text.Encoding.UTF8.GetBytes(raw)));
            var res = await Factory.Browser().SendAsync(HttpMethod.Post, "/api/webhooks/razorpayx", new StringContent(raw, System.Text.Encoding.UTF8, "application/json"),
                headers: new() { ["x-razorpay-signature"] = sig, ["x-razorpay-event-id"] = eventId });
            return res.Status;
        }
        Assert.Equal(200, await Send("payout.processed", "pout_SYNTH_1", ",\"utr\":\"UTR123\"", "evt_synth_1"));
        Assert.Equal("paid", await ApiFactory.DbScalarAsync<string>("SELECT status FROM payouts WHERE id = @paid", new { paid }));
        Assert.Equal("UTR123", await ApiFactory.DbScalarAsync<string>("SELECT utr FROM payouts WHERE id = @paid", new { paid }));
        Assert.Equal(200, await Send("payout.failed", "pout_SYNTH_2", ",\"status_details\":{\"description\":\"Beneficiary bank is down\"}", "evt_synth_2"));
        Assert.Equal("failed", await ApiFactory.DbScalarAsync<string>("SELECT status FROM payouts WHERE id = @failed", new { failed }));
        Assert.Equal("Beneficiary bank is down", await ApiFactory.DbScalarAsync<string>("SELECT failure_reason FROM payouts WHERE id = @failed", new { failed }));
        Assert.Equal(200, await Send("payout.processed", "pout_SYNTH_UNKNOWN", "", "evt_synth_3"));  // an unknown payout changes nothing
    }

    [Fact]
    public async Task Courier_tracking_moves_the_package_to_shipped_then_delivered()
    {
        var admin = await Admin();
        var r = await admin.Put("/api/admin/integrations/shiprocket",
            new { values = new { email = "ship@example.com", password = "ship-pass-123", webhook_token = "ship-token-123" }, password = AdminPassword });
        Assert.True(r.Status == 200, r.ToString());
        var (variantId, productId, _) = await ShirtInStock("9400000207", "awb-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000207", "Meena");
        var addr = await AddAddress(buyer, state: "33");
        r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True(r.Status is 200 or 201, r.ToString());
        r = await buyer.Post("/api/orders", Order(addr));
        Assert.True(r.Status == 201, r.ToString());
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'packed', tracking_number = 'AWB-SYNTH-1' WHERE order_id = @orderId", new { orderId });
        async Task<int> Track(string status, string at)
        {
            var raw = "{\"awb\":\"AWB-SYNTH-1\",\"current_status\":\"" + status + "\",\"current_timestamp\":\"" + at + "\"}";
            var res = await Factory.Browser().SendAsync(HttpMethod.Post, "/api/webhooks/shiprocket", new StringContent(raw, System.Text.Encoding.UTF8, "application/json"),
                headers: new() { ["x-api-key"] = "ship-token-123" });
            return res.Status;
        }
        Assert.Equal(200, await Track("IN TRANSIT", "2026-11-27 10:00"));
        Assert.Equal("shipped", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE order_id = @orderId", new { orderId }));
        Assert.Equal(200, await Track("DELIVERED", "2026-11-27 18:00"));
        Assert.Equal("delivered", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE order_id = @orderId", new { orderId }));
    }

    [Fact]
    public void Fee_gst_coupon_shares_and_shortfall_texts_follow_the_shop_rules()
    {
        Assert.Equal((1562L, 438L), BAL.FeesBAL.GstSplit(2000, 2800));  // 1562.5: an exact half rounds to even
        Assert.Equal((312L, 88L), BAL.FeesBAL.GstSplit(400, 2800));
        Assert.Equal((1695L, 305L), BAL.FeesBAL.GstSplit(2000, 1800));
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var parts = BAL.Money.Allocate(12000, new Dictionary<Guid, long> { [a] = 10000, [b] = 10000, [c] = 70000 });
        Assert.Equal((1333L, 1333L, 9334L), (parts[a], parts[b], parts[c]));  // the leftover paisa goes where it always has
        Assert.Equal("2", CouponsBAL.ShortfallRupees(250));
        Assert.Equal("4", CouponsBAL.ShortfallRupees(350));
        Assert.Equal("123,457", CouponsBAL.ShortfallRupees(12345678));  // grouped in thousands on every server
    }

    [Fact]
    public void Amounts_read_the_same_whatever_the_servers_regional_settings()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "en-IN", "de-DE", "en-US" })
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(name);
                Assert.Equal("₹123,456.50", BAL.Money.Rupees(12345650));
                Assert.Equal("-₹1,000.05", BAL.Money.Rupees(-100005));
                Assert.Equal("123,457", CouponsBAL.ShortfallRupees(12345678));
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    private sealed record RefundRow
    {
        public string ProviderPaymentId { get; init; } = "";
        public long AmountPaise { get; init; }
        public string Reason { get; init; } = "";
    }

    [Fact]
    public async Task Seller_bulk_edit_previews_then_applies_and_skips_bad_rows()
    {
        var admin = await Admin();
        var (vid, _, _) = await ShirtInStock("9400000401", "bulk-a");
        var otherVid = Guid.NewGuid(); // not one of this seller's versions
        var tn = await LoginPhone("9400000401", "Bulk Owner");
        async Task<long> Price() { using var scope = Factory.Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>().QueryFirstOrDefaultAsync<long>("SELECT price_paise FROM variants WHERE id=@vid", new { vid }); }
        var body = new { variant_ids = new[] { vid }, action = "price_percent", value = 10 };
        var r = await tn.Post("/api/seller/variants/bulk-edit", body);
        Assert.True(r.Status == 200, r.ToString());
        Assert.True(r.Json["dry_run"]!.GetValue<bool>()); Assert.Equal(1, r.Json["changed"]!.GetValue<int>()); Assert.Equal(110000, r.Json["rows"]![0]!["after"]!.GetValue<long>()); Assert.Equal(100000, await Price());
        r = await tn.Post("/api/seller/variants/bulk-edit", new { variant_ids = new[] { vid }, action = "price_percent", value = 10, dry_run = false });
        Assert.Equal(1, r.Json["changed"]!.GetValue<int>()); Assert.Equal(110000, await Price());
        r = await tn.Post("/api/seller/variants/bulk-edit", new { variant_ids = new[] { vid }, action = "price_percent", value = 500, dry_run = false });
        Assert.Equal(0, r.Json["changed"]!.GetValue<int>()); Assert.Equal("price_out_of_range", r.Json["rows"]![0]!["reason"]!.GetValue<string>()); Assert.Equal(110000, await Price());
        r = await tn.Post("/api/seller/variants/bulk-edit", new { variant_ids = new[] { otherVid }, action = "price_percent", value = 10, dry_run = false });
        Assert.Equal("not_yours", r.Json["rows"]![0]!["reason"]!.GetValue<string>());
        r = await tn.Post("/api/seller/variants/bulk-edit", new { variant_ids = new[] { vid }, action = "stock_add", value = 5, dry_run = false });
        Assert.Equal(1, r.Json["changed"]!.GetValue<int>()); Assert.Equal(15, r.Json["rows"]![0]!["after"]!.GetValue<long>());
        Assert.Equal("invalid_action", (await tn.Post("/api/seller/variants/bulk-edit", new { variant_ids = new[] { vid }, action = "nope" })).ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { bulk_edit = new { enabled = false } })).Status);
        Assert.Equal("bulk_edit_off", (await tn.Post("/api/seller/variants/bulk-edit", body)).ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { bulk_edit = new { enabled = true } })).Status);
    }

    [Fact]
    public async Task Seller_bulk_edit_csv_round_trip()
    {
        var (vid, _, _) = await ShirtInStock("9400000411", "bulk-csv");
        var tn = await LoginPhone("9400000411", "Csv Owner");
        
        async Task<long> Price() { using var scope = Factory.Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>().QueryFirstOrDefaultAsync<long>("SELECT price_paise FROM variants WHERE id=@vid", new { vid }); }
        static MultipartFormDataContent Up(string csv) { var f = new MultipartFormDataContent(); f.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(csv)), "file", "v.csv"); return f; }
        var dl = await tn.Get("/api/seller/variants/bulk-edit.csv");
        Assert.Equal(200, dl.Status);
        var line = dl.Text.Split("\n").First(l => l.StartsWith(vid.ToString()));
        Assert.Contains(",1000.00,10,yes", line);
        var r = await tn.Post("/api/seller/variants/bulk-edit.csv", Up($"id,price,stock,active\n{vid},1100,15,yes\n"));
        Assert.True(r.Json["dry_run"]!.GetValue<bool>()); Assert.Equal(1, r.Json["changed"]!.GetValue<int>()); Assert.Equal(110000, r.Json["rows"]![0]!["changes"]!["price"]!["after"]!.GetValue<long>()); Assert.Equal(100000, await Price());
        r = await tn.Post("/api/seller/variants/bulk-edit.csv?dry_run=false", Up($"id,price,stock,active\n{vid},1100,15,yes\n"));
        Assert.Equal(1, r.Json["changed"]!.GetValue<int>()); Assert.Equal(110000, await Price());
        r = await tn.Post("/api/seller/variants/bulk-edit.csv?dry_run=false", Up($"id,price\n{vid},5000\n{vid},1200\nnot-an-id,1\n"));
        Assert.Equal(["price_out_of_range", "duplicate_row", "bad_id"], r.Json["rows"]!.AsArray().Select(x => x!["reason"]!.GetValue<string>()).ToArray()); Assert.Equal(0, r.Json["changed"]!.GetValue<int>());
        r = await tn.Post("/api/seller/variants/bulk-edit.csv?dry_run=false", Up($"id,price\n{Guid.NewGuid()},900\n")); // not one of this seller's versions
        Assert.Equal("not_yours", r.Json["rows"]![0]!["reason"]!.GetValue<string>()); Assert.Equal(110000, await Price());
        Assert.Equal("bad_number", (await tn.Post("/api/seller/variants/bulk-edit.csv", Up($"id,price\n{vid},abc\n"))).Json["rows"]![0]!["reason"]!.GetValue<string>());
        Assert.Equal("invalid_file", (await tn.Post("/api/seller/variants/bulk-edit.csv", Up("name,price\nX,1\n"))).ErrorCode);
        var sku = line.Split(',')[1];
        string[] Reasons(Res res) => res.Json["rows"]!.AsArray().Select(x => x!["reason"]?.GetValue<string>() ?? "ok").ToArray();
        Assert.Equal(["no_change"], Reasons(await tn.Post("/api/seller/variants/bulk-edit.csv", Up($"sku,price\n{sku},1100\n")))); // matched on SKU
        r = await tn.Post("/api/seller/variants/bulk-edit.csv?dry_run=false", Up($"sku,price,stock\n{sku.ToLowerInvariant()},1150,9\nNOPE-1,5,1\n{vid},1,1\n"));
        Assert.Equal(["ok", "unknown_sku", "unknown_sku"], Reasons(r)); Assert.Equal(vid.ToString(), r.Json["rows"]![0]!["id"]!.GetValue<string>()); Assert.Equal(115000, await Price());
        r = await tn.Post("/api/seller/variants/bulk-edit.csv?dry_run=false", Up($"id,sku,price\n{vid},{sku},1200\n,{sku},1250\n"));
        Assert.Equal(["ok", "duplicate_row"], Reasons(r)); Assert.Equal(120000, await Price());
    }

    [Fact]
    public async Task Scorecard_auto_suspend_stops_a_critical_seller_once_and_only_when_switched_on()
    {
        var admin = await Admin();
        var (variantId, productId, sellerId) = await ShirtInStock("9400000421", "auto-susp");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000421", "Susp Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Equal(201, (await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") })).Status);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { scorecard = new { enabled = true, min_orders = 1, ship_within_hours = 1 } })).Status);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET created_at = @t WHERE seller_id = @sellerId", new { t = Now.AddHours(-5), sellerId });
        using var scope = Factory.Services.CreateScope();
        var growth = scope.ServiceProvider.GetRequiredService<IGrowthBAL>();
        var notify = scope.ServiceProvider.GetRequiredService<ICatalogNotifyBAL>();
        var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        async Task<string> Status() => await db.QueryFirstOrDefaultAsync<string>("SELECT status FROM sellers WHERE id = @sellerId", new { sellerId }) ?? "";
        Assert.Equal(0, await growth.AutoSuspendAsync(notify)); Assert.Equal("approved", await Status()); // auto_suspend is off
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { scorecard = new { auto_suspend = true } })).Status);
        Assert.Equal(1, await growth.AutoSuspendAsync(notify)); Assert.Equal("suspended", await Status());
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM audit_logs WHERE action = 'seller.auto_suspend' AND actor_user_id IS NULL AND detail LIKE '%late shipments%'"));
        Assert.Equal(0, await growth.AutoSuspendAsync(notify)); // already suspended
        Assert.Equal(200, (await admin.Post($"/api/admin/sellers/{sellerId}/approve", new { })).Status);
        Assert.Equal(0, await growth.AutoSuspendAsync(notify)); Assert.Equal("approved", await Status()); // not suspended again for the same old orders
    }

    [Fact]
    public async Task Saved_search_notes_a_shopper_about_new_matching_products()
    {
        var (_, productId, _) = await ShirtInStock("9400000302", "kurta-search");
        var buyer = await LoginPhone("9770000051", "Search Buyer"); var other = await LoginPhone("9770000052", "Other");
        var admin = await Admin(); var uid = Guid.Parse(buyer.Id);
        Assert.Equal("saved_searches_off", (await buyer.Post("/api/saved-searches", new { query = "silk kurta" })).ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { saved_searches = new { enabled = true, max_per_user = 2, min_hours_between_alerts = 1 } })).Status);
        var ra = await buyer.Post("/api/saved-searches", new { query = "  Silk   Kurta ", max_price_paise = 150000 }); Assert.True(ra.Status == 201, ra.ToString()); var a = ra.Json;
        Assert.Equal(a["id"]!.GetValue<string>(), (await buyer.Post("/api/saved-searches", new { query = "silk kurta", max_price_paise = 150000 })).Json["id"]!.GetValue<string>());
        Assert.Equal("invalid_query", (await buyer.Post("/api/saved-searches", new { query = "!!" })).ErrorCode);
        Assert.Equal(201, (await buyer.Post("/api/saved-searches", new { query = "denim jacket" })).Status);
        Assert.Equal("too_many_searches", (await buyer.Post("/api/saved-searches", new { query = "third one" })).ErrorCode);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        var notify = scope.ServiceProvider.GetRequiredService<ICatalogNotifyBAL>();
        Task<int> Run() => SavedSearches.SendMatchesAsync(db, notify);
        async Task<long> Count() => await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE user_id = @uid AND event = 'saved_search_match'", new { uid });
        Assert.Equal(0, await Run()); Assert.Equal(0, await Count());
        await ApiFactory.DbExecAsync("UPDATE products SET title = 'Silk Kurta Premium', price_from = 199900, approved_at = UTC_TIMESTAMP(6) WHERE id = @productId", new { productId });
        Assert.Equal(0, await Run());
        await ApiFactory.DbExecAsync("UPDATE products SET title = 'Festive Silk Kurta Set', price_from = 129900, approved_at = UTC_TIMESTAMP(6) WHERE id = @productId", new { productId });
        Assert.Equal(1, await Run()); Assert.Equal(1, await Count());
        var note = (await buyer.Get("/api/notifications")).Json["items"]!.AsArray().First(n => n!["title"]!.GetValue<string>().StartsWith("New for your search"))!;
        Assert.Contains("Festive Silk Kurta Set", note["body"]!.GetValue<string>());
        Assert.Equal(0, await Run());
        var mine = (await buyer.Get("/api/saved-searches")).Json;
        Assert.Equal(2, mine["items"]!.AsArray().Count);
        Assert.Equal(200, (await buyer.Delete("/api/saved-searches/" + a["id"]!.GetValue<string>())).Status);
        var left = (await buyer.Get("/api/saved-searches")).Json["items"]!.AsArray(); Assert.Single(left);
        Assert.Equal(200, (await other.Delete("/api/saved-searches/" + left[0]!["id"]!.GetValue<string>())).Status);
        Assert.Single((await buyer.Get("/api/saved-searches")).Json["items"]!.AsArray());
    }

    [Fact]
    public async Task Remote_area_surcharge_is_added_per_seller_package_and_waived_when_free()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000303", "remote-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000061", "Remote Buyer");
        var near = await AddAddress(buyer, state: "33");
        var far = await AddAddress(buyer, state: "33", pincode: "744101");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        async Task<(long Total, long Ship)> Quote(string addr)
        {
            var q = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json;
            return (q["summary"]!["grand_total"]!.GetValue<long>(), q["groups"]![0]!["shipping_fee"]!.GetValue<long>());
        }
        var (baseTotal, baseShip) = await Quote(far);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { enabled = true, remote_prefixes = "744, 19", remote_surcharge_paise = 6000 } })).Status);
        Assert.Equal(baseTotal, (await Quote(near)).Total);
        Assert.Equal(baseShip == 0 ? baseTotal : baseTotal + 6000, (await Quote(far)).Total);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { waive_when_free = false } })).Status);
        var (quoted, _) = await Quote(far);
        Assert.Equal(baseTotal + 6000, quoted);
        var r = await buyer.Post("/api/orders", new { address_id = far, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), expected_total = quoted });
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal(quoted, r.Json["order"]!["grand_total"]!.GetValue<long>());
        Assert.Equal(400, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { remote_surcharge_paise = 9999999 } })).Status);
    }

    [Fact]
    public async Task Return_photos_are_off_until_staff_switch_them_on()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000305", "photo-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000072", "Photo Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        var subId = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        var items = new[] { new { order_item_id = Guid.NewGuid(), qty = 1 } };
        static MultipartFormDataContent Form() { var f = new MultipartFormDataContent(); f.Add(new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAZAAAAGQCAIAAAAP3aGbAAAFNUlEQVR4nO3UMQ0AIADAMEAI/qUgCwt8ZEmrYNfm2XsAFKzfAQCvDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwgw7CADMMCMgwLyDAsIMOwgAzDAjIMC8gwLCDDsIAMwwIyDAvIMCwg4wJyZAQkd7kafwAAAABJRU5ErkJggg==")), "file", "p.png"); return f; }
        Assert.False((await buyer.Get("/api/returns/reasons")).Json["photos"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("photos_off", (await buyer.Post("/api/returns", new { sub_order_id = subId, items, reason = "damaged", refund_upi = "r@okaxis", photos = new[] { "http://x/y.png" } })).ErrorCode);
        Assert.Equal("photos_off", (await buyer.Post("/api/returns/photos", Form())).ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { return_photos = new { enabled = true, required_for_defects = true, max_photos = 2 } })).Status);
        var cfg = (await buyer.Get("/api/returns/reasons")).Json["photos"]!;
        Assert.Equal(2, cfg["max"]!.GetValue<int>()); Assert.True(cfg["required_for_defects"]!.GetValue<bool>());
        Assert.Equal("photos_required", (await buyer.Post("/api/returns", new { sub_order_id = subId, items, reason = "damaged", refund_upi = "r@okaxis" })).ErrorCode);
        Assert.Equal("invalid_photos", (await buyer.Post("/api/returns", new { sub_order_id = subId, items, reason = "damaged", refund_upi = "r@okaxis", photos = new[] { "https://elsewhere.example/a.png" } })).ErrorCode);
        var up = await buyer.Post("/api/returns/photos", Form()); Assert.True(up.Status == 201, up.ToString());
        var url = up.Json["url"]!.GetValue<string>(); Assert.Contains("/return-photos/", url);
        Assert.Equal("invalid_photos", (await buyer.Post("/api/returns", new { sub_order_id = subId, items, reason = "damaged", refund_upi = "r@okaxis", photos = new[] { url, url + "?a", url + "?b" } })).ErrorCode);
        // a valid photo passes the photo checks; the order is not delivered yet, so the item itself is refused
        Assert.Equal("not_returnable", (await buyer.Post("/api/returns", new { sub_order_id = subId, items, reason = "damaged", refund_upi = "r@okaxis", photos = new[] { url } })).ErrorCode);
    }

    [Fact]
    public async Task Staff_can_rename_and_switch_off_return_reasons()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000304", "reasons-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000071", "Reasons Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var subId = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        static string[] Codes(Res r) => r.Json["reasons"]!.AsArray().Select(x => x!["code"]!.GetValue<string>()).ToArray();
        Assert.Contains("quality", Codes(await buyer.Get("/api/returns/reasons")));
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { return_reasons = new { label_size_fit = "Does not fit me", off_quality = true } })).Status);
        var r = await buyer.Get("/api/returns/reasons");
        Assert.DoesNotContain("quality", Codes(r)); Assert.Equal(6, Codes(r).Length);
        Assert.Equal("Does not fit me", r.Json["reasons"]!.AsArray().First(x => x!["code"]!.GetValue<string>() == "size_fit")!["label"]!.GetValue<string>());
        var body = new { sub_order_id = subId, items = new[] { new { order_item_id = Guid.NewGuid(), qty = 1 } }, reason = "quality", refund_upi = "r@okaxis" };
        Assert.Equal("invalid_reason", (await buyer.Post("/api/returns", body)).ErrorCode);
        Assert.NotEqual("invalid_reason", (await buyer.Post("/api/returns", new { body.sub_order_id, body.items, reason = "size_fit", body.refund_upi })).ErrorCode);
    }

    [Fact]
    public async Task Automatic_coupon_applies_without_a_code_only_when_switched_on()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000391", "auto-shirt");
        await Refresh(productId);
        var made = await admin.Post("/api/admin/coupons", new { code = "AUTO10", description = "", kind = "percent", value = 1000, max_discount_paise = 100000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true });
        Assert.True(made.Status == 201 && made.Json["is_automatic"]!.GetValue<bool>(), made.ToString());
        await admin.Post("/api/admin/coupons", new { code = "SMALLAUTO", description = "", kind = "flat", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true });
        var buyer = await LoginPhone("9620000391", "Auto Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Null((await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["coupon"]);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { auto_discounts = new { enabled = true } })).Status);
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" });
        var c = q.Json["coupon"]!;
        Assert.Equal("AUTO10", c["code"]!.GetValue<string>());
        Assert.True(c["automatic"]!.GetValue<bool>());
        var typed = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "SMALLAUTO" })).Json["coupon"]!;
        Assert.Equal("SMALLAUTO", typed["code"]!.GetValue<string>());
        Assert.Null(typed["automatic"]);
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM coupon_redemptions"));
    }

    [Fact]
    public async Task Automatic_coupon_with_a_per_user_limit_stops_after_the_customers_first_order()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000451", "once-auto-shirt");
        await Refresh(productId);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { auto_discounts = new { enabled = true } })).Status);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "ONCEAUTO", description = "", kind = "percent", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true })).Status);
        var first = await LoginPhone("9620000451", "Once Buyer"); var other = await LoginPhone("9620000452", "Other Buyer");
        var a1 = await AddAddress(first, state: "33"); var a2 = await AddAddress(other, state: "33");
        await first.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        await other.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Equal("ONCEAUTO", (await first.Post("/api/checkout/quote", new { address_id = a1, payment_method = "cod" })).Json["coupon"]!["code"]!.GetValue<string>());
        var o = await first.Post("/api/orders", new { address_id = a1, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        await first.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Null((await first.Post("/api/checkout/quote", new { address_id = a1, payment_method = "cod" })).Json["coupon"]);   // used once: no longer applied to this customer
        Assert.Equal("ONCEAUTO", (await other.Post("/api/checkout/quote", new { address_id = a2, payment_method = "cod" })).Json["coupon"]!["code"]!.GetValue<string>());   // another customer still gets it
    }

    [Fact]
    public async Task Cart_hint_names_the_missing_product_of_an_automatic_bundle()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000481", "setnudge-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000482", "setnudge-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { auto_discounts = new { enabled = true } })).Status);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "AUTOSET", description = "", kind = "bundle", value = 10, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true, product_slugs = new[] { "setnudge-shirt-a", "setnudge-shirt-b" } })).Status);
        var titleB = await ApiFactory.DbScalarAsync<string>("SELECT title FROM products WHERE id = @id", new { id = prodB });
        var buyer = await LoginPhone("9620000481", "Set Nudge Buyer");
        var addr = await AddAddress(buyer, state: "33");
        async Task<List<string>> Hints() => ((await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["hints"]?.AsArray() ?? []).Select(h => h!.GetValue<string>()).ToList();
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        Assert.Contains($"Add {titleB} to get 10% off the set", await Hints());
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });
        Assert.Equal("AUTOSET", (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["coupon"]!["code"]!.GetValue<string>());
        Assert.DoesNotContain(await Hints(), h => h.Contains("the set"));
    }

    [Fact]
    public async Task Free_delivery_code_zeroes_the_delivery_fee_in_the_quote_and_the_order()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000491", "freeship-shirt");
        await Refresh(productId);
        var price = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = variantId });
        Assert.Equal(200, (await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 5_000_000 } })).Status);   // nothing is free by the threshold
        try
        {
            object Body(bool auto, long min) => new { code = "SHIPFREE", description = "", kind = "freeship", value = 1, min_order_paise = min, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = auto };
            Assert.Equal(400, (await admin.Post("/api/admin/coupons", Body(true, 0))).Status);            // has to be typed
            Assert.Equal(201, (await admin.Post("/api/admin/coupons", Body(false, price * 5))).Status);
            var buyer = await LoginPhone("9620000491", "Free Ship Buyer");
            var addr = await AddAddress(buyer, state: "33");
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            Task<Res> Quote(string? code = null) => buyer.Post("/api/checkout/quote", code is null ? new { address_id = addr, payment_method = "cod", coupon_code = (string?)null } : new { address_id = addr, payment_method = "cod", coupon_code = (string?)code });
            var plain = (await Quote()).Json;
            var ship = plain["summary"]!["shipping_total"]!.GetValue<long>();
            Assert.True(ship > 0);
            var low = (await Quote("SHIPFREE")).Json;
            Assert.NotNull(low["coupon"]!["error"]);                                                  // minimum order not met: nothing changes
            Assert.Equal(ship, low["summary"]!["shipping_total"]!.GetValue<long>());
            await ApiFactory.DbExecAsync("UPDATE coupons SET min_order_paise = 0 WHERE code = 'SHIPFREE'");
            var q = (await Quote("SHIPFREE")).Json;
            Assert.Null(q["coupon"]!["error"]); Assert.True(q["coupon"]!["free_shipping"]!.GetValue<bool>()); Assert.Equal(0, q["coupon"]!["discount"]!.GetValue<long>());
            Assert.Equal(0, q["summary"]!["shipping_total"]!.GetValue<long>());
            Assert.Equal(plain["summary"]!["grand_total"]!.GetValue<long>() - ship, q["summary"]!["grand_total"]!.GetValue<long>());
            var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "SHIPFREE", expected_total = q["summary"]!["grand_total"]!.GetValue<long>() });
            Assert.True(r.Status == 201, r.ToString());
            var orderId = r.Json["order"]!["id"]!.GetValue<string>();
            Assert.Equal(q["summary"]!["grand_total"]!.GetValue<long>(), r.Json["order"]!["grand_total"]!.GetValue<long>());
            Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(shipping_fee), 0) FROM sub_orders WHERE order_id = @orderId", new { orderId }));
            Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT used_count FROM coupons WHERE code = 'SHIPFREE'"));
            Assert.Equal(200, (await buyer.Post($"/api/orders/{orderId}/cancel", new { reason = "Ordered by mistake" })).Status);
            Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT used_count FROM coupons WHERE code = 'SHIPFREE'"));
        }
        finally { await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 49900 } }); }
    }

    [Fact]
    public async Task Most_units_per_order_limits_the_cart_and_blocks_the_order()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000492", "maxqty-shirt");
        await Refresh(productId);
        var slug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @productId", new { productId });
        await ApiFactory.DbExecAsync("UPDATE products SET details = JSON_SET(COALESCE(details, JSON_OBJECT()), '$.max_qty', 2) WHERE id = @productId", new { productId });
        var buyer = await LoginPhone("9620000492", "Limit Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var page = (await Factory.CreateClient().GetFromJsonAsync<JsonObject>($"/api/catalog/products/{slug}"))!;
        Assert.Equal(2, page["max_qty"]!.GetValue<int>());
        var r = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 5 });
        Assert.Equal(200, r.Status);
        Assert.Contains("limited to 2", r.Json["notice"]!.GetValue<string>());
        Assert.Equal(2, r.Json["groups"]![0]!["lines"]![0]!["qty"]!.GetValue<int>());
        await ApiFactory.DbExecAsync("UPDATE products SET details = JSON_SET(details, '$.max_qty', 1) WHERE id = @productId", new { productId });   // the seller lowers it later
        var cart = await buyer.Get("/api/cart");
        Assert.Contains("limited to 1", cart.Json["groups"]![0]!["lines"]![0]!["problem"]!.GetValue<string>());
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), expected_total = cart.Json["summary"]!["grand_total"]!.GetValue<long>() });
        Assert.True(o.Status >= 400, o.ToString());
        await ApiFactory.DbExecAsync("UPDATE products SET details = JSON_SET(details, '$.max_qty', 0) WHERE id = @productId", new { productId });
        Assert.Null((await Factory.CreateClient().GetFromJsonAsync<JsonObject>($"/api/catalog/products/{slug}"))!["max_qty"]);
    }

    [Fact]
    public async Task Weight_surcharge_is_waived_by_free_shipping_coupon_and_by_threshold()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000494", "weight-combo-shirt");
        await Refresh(productId);
        await ApiFactory.DbExecAsync("UPDATE variants SET weight_grams = 500 WHERE id = @variantId", new { variantId });
        Assert.Equal(200, (await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 5_000_000 } })).Status);
        try
        {
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { shipping_per_kg_paise = 1000, shipping_free_grams = 1000 })).Status);
            Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "SHIPFREE2", description = "", kind = "freeship", value = 1, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
            var buyer = await LoginPhone("9620000494", "Combo Buyer");
            var addr = await AddAddress(buyer, state: "33");
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 5 });          // 2500 g: two started kg over
            Task<Res> Quote(string? code = null) => buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = code });
            var plain = (await Quote()).Json["summary"]!;
            var ship = plain["shipping_total"]!.GetValue<long>();
            Assert.True(ship > 2000);
            var q = (await Quote("SHIPFREE2")).Json["summary"]!;
            Assert.Equal(0, q["shipping_total"]!.GetValue<long>());                                  // the coupon waives delivery and the surcharge
            Assert.Equal(plain["grand_total"]!.GetValue<long>() - ship, q["grand_total"]!.GetValue<long>());
            Assert.Equal(200, (await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 1 } })).Status);
            Assert.Equal(0, (await Quote()).Json["summary"]!["shipping_total"]!.GetValue<long>());   // the threshold waives it too
        }
        finally
        {
            await admin.Put("/api/admin/settings", new { shipping_per_kg_paise = 0 });
            await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 49900 } });
        }
    }

    [Fact]
    public async Task Cancelling_a_paid_order_refunds_the_weight_surcharge_too()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000495", "weight-refund-shirt");
        await Refresh(productId);
        await ApiFactory.DbExecAsync("UPDATE variants SET weight_grams = 500 WHERE id = @variantId", new { variantId });
        Assert.Equal(200, (await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 5_000_000 } })).Status);
        try
        {
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { shipping_per_kg_paise = 1000, shipping_free_grams = 1000 })).Status);
            var buyer = await LoginPhone("9620000495", "Refund Weight Buyer");
            var addr = await AddAddress(buyer, state: "33");
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 5 });
            var q = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["summary"]!;
            var total = q["grand_total"]!.GetValue<long>();
            var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), expected_total = total });   // placed as COD, then marked as paid online below: no gateway in tests
            Assert.True(r.Status == 201, r.ToString());
            var orderId = r.Json["order"]!["id"]!.GetValue<string>();
            await ApiFactory.DbExecAsync("UPDATE orders SET payment_method = 'online', payment_status = 'paid' WHERE id = @orderId", new { orderId });
            await ApiFactory.DbExecAsync("INSERT INTO payments (id, order_id, provider, provider_order_id, provider_payment_id, amount_paise, currency, status, method, error) VALUES (UUID(), @orderId, 'razorpay', 'order_SYNTH_W', 'pay_SYNTH_WEIGHT', @total, 'INR', 'captured', '', '')", new { orderId, total });
            var c = await buyer.Post($"/api/orders/{orderId}/cancel", new { reason = "Changed my mind" });
            Assert.True(c.Status == 200, c.ToString());
            Assert.Equal(total, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount_paise), 0) FROM refunds WHERE order_id = @orderId", new { orderId }));   // goods, delivery and the surcharge all go back
        }
        finally
        {
            await admin.Put("/api/admin/settings", new { shipping_per_kg_paise = 0 });
            await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 49900 } });
        }
    }

    [Fact]
    public async Task Weight_surcharge_adds_per_started_kg_above_the_free_weight()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000493", "weight-shirt");
        await Refresh(productId);
        await ApiFactory.DbExecAsync("UPDATE variants SET weight_grams = 500 WHERE id = @variantId", new { variantId });
        Assert.Equal(200, (await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 5_000_000 } })).Status);
        try
        {
            var buyer = await LoginPhone("9620000493", "Weight Buyer");
            var addr = await AddAddress(buyer, state: "33");
            Task<Res> Quote() => buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" });
            async Task<long> Ship() => (await Quote()).Json["summary"]!["shipping_total"]!.GetValue<long>();
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 3 });
            var baseFee = await Ship();
            Assert.True(baseFee > 0);
            var set = await admin.Put("/api/admin/settings", new { shipping_per_kg_paise = 1000, shipping_free_grams = 1000 });
            Assert.True(set.Status == 200, set.ToString());
            Assert.Equal(baseFee + 1000, await Ship());                       // 1500 g: 500 g over, one started kg
            await buyer.Put("/api/cart/items", new { variant_id = variantId, qty = 2 });
            Assert.Equal(baseFee, await Ship());                              // 1000 g is covered
            await buyer.Put("/api/cart/items", new { variant_id = variantId, qty = 5 });
            var q = (await Quote()).Json;
            Assert.Equal(baseFee + 2000, q["summary"]!["shipping_total"]!.GetValue<long>());   // 2500 g: two started kg
            var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), expected_total = q["summary"]!["grand_total"]!.GetValue<long>() });
            Assert.True(r.Status == 201, r.ToString());
            var orderId = r.Json["order"]!["id"]!.GetValue<string>();
            Assert.Equal(baseFee + 2000, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(shipping_fee), 0) FROM sub_orders WHERE order_id = @orderId", new { orderId }));
            long Est() => Factory.CreateClient().GetFromJsonAsync<JsonObject>($"/api/catalog/delivery-estimate?variant_id={variantId}&pincode=641001").Result!["delivery_fee_paise"]!.GetValue<long>();
            var plainEst = Est();
            await ApiFactory.DbExecAsync("UPDATE variants SET weight_grams = 2500 WHERE id = @variantId", new { variantId });
            Assert.Equal(plainEst + 2000, Est());                             // the product page estimate (one unit) follows the same rule
            Assert.Equal(400, (await admin.Put("/api/admin/settings", new { shipping_per_kg_paise = 100001 })).Status);
        }
        finally
        {
            await admin.Put("/api/admin/settings", new { shipping_per_kg_paise = 0 });
            await admin.Put("/api/admin/checkout", new { marketplace = new { free_shipping_threshold_paise = 49900 } });
        }
    }

    [Fact]
    public async Task Cart_hint_also_covers_an_automatic_buy_x_get_y_offer()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000471", "nudge-bxgy-shirt");
        await Refresh(productId);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { auto_discounts = new { enabled = true } })).Status);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "AUTOB2G1", description = "", kind = "bxgy", value = 100, buy_qty = 2, get_qty = 1, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true })).Status);
        var buyer = await LoginPhone("9620000471", "Bxgy Nudge Buyer");
        var addr = await AddAddress(buyer, state: "33");
        async Task<List<string>> Hints() => ((await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["hints"]?.AsArray() ?? []).Select(h => h!.GetValue<string>()).ToList();
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Contains("Add 2 more items to get 1 free", await Hints());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Contains("Add 1 more item to get 1 free", await Hints());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Equal("AUTOB2G1", (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["coupon"]!["code"]!.GetValue<string>());
        Assert.DoesNotContain(await Hints(), h => h.Contains("free"));
    }

    [Fact]
    public async Task Cart_hint_says_how_many_more_items_unlock_an_automatic_volume_offer()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000461", "nudge-shirt");
        await Refresh(productId);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { auto_discounts = new { enabled = true } })).Status);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "NUDGE15", description = "", kind = "volume", value = 15, buy_qty = 3, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true })).Status);
        var buyer = await LoginPhone("9620000461", "Nudge Buyer");
        var addr = await AddAddress(buyer, state: "33");
        async Task<List<string>> Hints() => ((await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["hints"]?.AsArray() ?? []).Select(h => h!.GetValue<string>()).ToList();
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Contains("Add 2 more items to get 15% off", await Hints());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Contains("Add 1 more item to get 15% off", await Hints());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" });
        Assert.Equal("NUDGE15", q.Json["coupon"]!["code"]!.GetValue<string>());
        Assert.DoesNotContain(await Hints(), h => h.Contains("15% off"));                    // unlocked: no hint left
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { auto_discounts = new { enabled = false } })).Status);
        Assert.DoesNotContain(await Hints(), h => h.Contains("15% off"));                    // switched off: no hint
    }

    [Fact]
    public async Task Buy_two_get_one_free_coupon_takes_the_cheapest_unit_off()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000392", "bxgy-shirt");
        await Refresh(productId);
        var bad = await admin.Post("/api/admin/coupons", new { code = "BADBX", description = "", kind = "bxgy", value = 100, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, buy_qty = 0, get_qty = 1 });
        Assert.True(bad.Status == 400, bad.ToString());
        var made = await admin.Post("/api/admin/coupons", new { code = "B2G1", description = "", kind = "bxgy", value = 100, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, buy_qty = 2, get_qty = 1 });
        Assert.True(made.Status == 201 && made.Json["buy_qty"]!.GetValue<int>() == 2, made.ToString());
        var buyer = await LoginPhone("9620000392", "Bxgy Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 2 });
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "B2G1" });
        Assert.Equal(0, q.Json["coupon"]!["discount"]!.GetValue<long>());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var before = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["summary"]!["grand_total"]!.GetValue<long>();
        q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "B2G1" });
        var d = q.Json["coupon"]!["discount"]!.GetValue<long>();
        Assert.True(d > 0 && q.Json["coupon"]!["error"] is null, q.ToString());
        Assert.Equal(before - d, q.Json["summary"]!["grand_total"]!.GetValue<long>());
    }

    [Fact]
    public async Task Coupon_limited_to_chosen_products_only_counts_those()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000393", "only-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000394", "only-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        var body = new { code = "ONLYA", description = "", kind = "percent", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, product_slugs = new[] { "only-shirt-a" } };
        var made = await admin.Post("/api/admin/coupons", body);
        Assert.True(made.Status == 201 && made.Json["product_slugs"]!.AsArray().Count == 1, made.ToString());
        var bad = await admin.Post("/api/admin/coupons", new { body.description, code = "NOSUCH", body.kind, body.value, body.min_order_paise, body.per_user_limit, body.is_active, body.show_on_checkout, product_slugs = new[] { "no-such-product" } });
        Assert.True(bad.Status == 400 && bad.ErrorCode == "product_not_found", bad.ToString());
        var buyer = await LoginPhone("9620000393", "Product Coupon Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "ONLYA" });
        Assert.NotNull(q.Json["coupon"]!["error"]);
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "ONLYA" });
        var price = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varA });
        Assert.Null(q.Json["coupon"]!["error"]);
        Assert.Equal(price / 10, q.Json["coupon"]!["discount"]!.GetValue<long>());
        var listed = (await admin.Get("/api/admin/coupons")).Json.AsArray().First(x => x!["code"]!.GetValue<string>() == "ONLYA")!;
        Assert.Equal("only-shirt-a", listed["product_slugs"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Bundle_coupon_needs_every_product_of_the_set()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000395", "bundle-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000396", "bundle-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        object Body(string[] slugs, int value = 10) => new { code = "SETDEAL", description = "", kind = "bundle", value, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, product_slugs = slugs };
        Assert.Equal(400, (await admin.Post("/api/admin/coupons", Body(new[] { "bundle-shirt-a" }))).Status);   // one product is not a bundle
        Assert.Equal(400, (await admin.Post("/api/admin/coupons", Body(new[] { "bundle-shirt-a", "bundle-shirt-b" }, 95))).Status);
        var made = await admin.Post("/api/admin/coupons", Body(new[] { "bundle-shirt-a", "bundle-shirt-b" }));
        Assert.True(made.Status == 201, made.ToString());
        var buyer = await LoginPhone("9620000395", "Bundle Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 2 });
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "SETDEAL" });
        Assert.NotNull(q.Json["coupon"]!["error"]);                                    // shirt B is missing
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });
        q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "SETDEAL" });
        var a = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varA });
        var b = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varB });
        Assert.Null(q.Json["coupon"]!["error"]);
        Assert.Equal((a + b) / 10, q.Json["coupon"]!["discount"]!.GetValue<long>());   // one complete set; the second A is not part of it
    }

    [Fact]
    public async Task Volume_offer_counts_units_across_variants_of_the_product()
    {
        var admin = await Admin();
        var (varA, prodA, sellerA) = await ShirtInStock("9400000441", "varmix-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000442", "varmix-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        var varA2 = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO variants (id, product_id, seller_id, sku, options, mrp_paise, price_paise, stock, weight_grams, net_qty, is_active, created_at, updated_at) " +
            "VALUES (@varA2, @prodA, @sellerA, 'VARMIX-2', CAST('{}' AS JSON), 200000, 100000, 10, 500, NULL, 1, @now, @now)", new { varA2, prodA, sellerA, now = DateTime.UtcNow });
        await ApiFactory.DbExecAsync("INSERT INTO inventory_levels (variant_id, warehouse_id, quantity, updated_at) SELECT @varA2, warehouse_id, 10, @now FROM inventory_levels WHERE variant_id = @varA", new { varA2, varA, now = DateTime.UtcNow });
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "VARMIX", description = "", kind = "volume", value = 10, buy_qty = 2, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, product_slugs = new[] { "varmix-shirt-a" } })).Status);
        var buyer = await LoginPhone("9620000441", "Variant Mix Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });     // another product does not count
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "VARMIX" });
        Assert.NotNull(q.Json["coupon"]!["error"]);
        await buyer.Post("/api/cart/items", new { variant_id = varA2, qty = 1 });    // a second variant of the same shirt does
        q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "VARMIX" });
        Assert.Null(q.Json["coupon"]!["error"]);
        Assert.Equal(200000L * 10 / 100, q.Json["coupon"]!["discount"]!.GetValue<long>());
    }

    [Fact]
    public async Task Volume_coupon_needs_the_minimum_number_of_items()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000397", "volume-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000398", "volume-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        object Body(int min, int value = 15) => new { code = "BUY3SAVE", description = "", kind = "volume", value, buy_qty = min, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, product_slugs = new[] { "volume-shirt-a" } };
        Assert.Equal(400, (await admin.Post("/api/admin/coupons", Body(1))).Status);
        Assert.Contains((await admin.Post("/api/admin/coupons", Body(3, 95))).Status, new[] { 400, 422 });
        var made = await admin.Post("/api/admin/coupons", Body(3));
        Assert.True(made.Status == 201 && made.Json["buy_qty"]!.GetValue<int>() == 3 && made.Json["get_qty"]!.GetValue<int>() == 0, made.ToString());
        var buyer = await LoginPhone("9620000397", "Volume Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 2 });
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 5 });    // not in the offer
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "BUY3SAVE" });
        Assert.NotNull(q.Json["coupon"]!["error"]);                                  // two eligible units: not enough
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = "BUY3SAVE" });
        var a = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varA });
        Assert.Null(q.Json["coupon"]!["error"]);
        Assert.Equal(a * 3 * 15 / 100, q.Json["coupon"]!["discount"]!.GetValue<long>());
    }

    [Fact]
    public async Task Bundle_block_hides_expired_used_up_and_switched_off_bundles()
    {
        var admin = await Admin();
        var (_, prodA, _) = await ShirtInStock("9400000431", "edge-shirt-a");
        var (_, prodB, _) = await ShirtInStock("9400000432", "edge-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "EDGESET", description = "", kind = "bundle", value = 10, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = true, product_slugs = new[] { "edge-shirt-a", "edge-shirt-b" } })).Status);
        var v = Factory.CreateClient();
        async Task<bool> Shown() => (await v.GetFromJsonAsync<JsonObject>("/api/catalog/products/edge-shirt-a/bundles"))!["bundles"]!.AsArray().Count > 0;
        Task Change(string set) => ApiFactory.DbExecAsync("UPDATE coupons SET " + set + " WHERE code = 'EDGESET'");
        Assert.True(await Shown());
        await Change("ends_at = UTC_TIMESTAMP() - INTERVAL 1 MINUTE"); Assert.False(await Shown());
        await Change("ends_at = NULL, starts_at = UTC_TIMESTAMP() + INTERVAL 1 DAY"); Assert.False(await Shown());
        await Change("starts_at = NULL, usage_limit = 1, used_count = 1"); Assert.False(await Shown());
        await Change("usage_limit = NULL, is_active = 0"); Assert.False(await Shown());
        await Change("is_active = 1"); Assert.True(await Shown());
    }

    [Fact]
    public async Task Bundle_block_lists_the_set_with_price_and_saving()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000421", "block-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000422", "block-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "SETBLOCK", description = "", kind = "bundle", value = 10, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = true, product_slugs = new[] { "block-shirt-a", "block-shirt-b" } })).Status);
        var pa = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varA });
        var pb = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varB });
        var v = Factory.CreateClient();
        foreach (var slug in new[] { "block-shirt-a", "block-shirt-b" })
        {
            var b = (await v.GetFromJsonAsync<JsonObject>($"/api/catalog/products/{slug}/bundles"))!["bundles"]!.AsArray();
            Assert.Single(b);
            Assert.Equal("SETBLOCK", b[0]!["code"]!.GetValue<string>());
            Assert.Equal(new[] { "block-shirt-a", "block-shirt-b" }, b[0]!["items"]!.AsArray().Select(i => i!["slug"]!.GetValue<string>()).ToArray());
            var total = pa + pb;
            Assert.Equal(total, b[0]!["total"]!.GetValue<long>()); Assert.Equal(total / 10, b[0]!["saving"]!.GetValue<long>()); Assert.Equal(total - total / 10, b[0]!["set_price"]!.GetValue<long>());
        }
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "QUIETSET", description = "", kind = "bundle", value = 20, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, product_slugs = new[] { "block-shirt-a", "block-shirt-b" } })).Status);
        Assert.Single((await v.GetFromJsonAsync<JsonObject>("/api/catalog/products/block-shirt-a/bundles"))!["bundles"]!.AsArray());
        await ApiFactory.DbExecAsync("UPDATE products SET in_stock = 0 WHERE id = @id", new { id = prodB });
        Assert.Empty((await v.GetFromJsonAsync<JsonObject>("/api/catalog/products/block-shirt-a/bundles"))!["bundles"]!.AsArray());
    }

    [Fact]
    public async Task A_coupon_for_chosen_products_is_offered_only_on_those_pages()
    {
        var admin = await Admin();
        var (_, prodA, _) = await ShirtInStock("9400000411", "offer-shirt-a");
        var (_, prodB, _) = await ShirtInStock("9400000412", "offer-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "SHIRTVOL", description = "", kind = "volume", value = 10, buy_qty = 2, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = true, product_slugs = new[] { "offer-shirt-a" } })).Status);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "ALLVOL", description = "", kind = "volume", value = 5, buy_qty = 3, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = true })).Status);
        var v = Factory.CreateClient();
        async Task<List<string>> Codes(string slug) => ((await v.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>($"/api/catalog/products/{slug}"))!["offers"]!.AsArray()).Select(o => o!["code"]!.GetValue<string>()).ToList();
        var onA = await Codes("offer-shirt-a"); var onB = await Codes("offer-shirt-b");
        Assert.Contains("SHIRTVOL", onA); Assert.Contains("ALLVOL", onA); Assert.Contains("ALLVOL", onB); Assert.DoesNotContain("SHIRTVOL", onB);
    }

    [Fact]
    public async Task Bundle_and_volume_offers_flow_into_the_order_and_come_back_on_cancel()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000399", "flow-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000400", "flow-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "SETDEAL2", description = "", kind = "bundle", value = 10, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, product_slugs = new[] { "flow-shirt-a", "flow-shirt-b" } })).Status);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "VOL2", description = "", kind = "volume", value = 10, buy_qty = 2, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false })).Status);
        var a = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varA });
        var b = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varB });
        foreach (var (code, phone) in new[] { ("SETDEAL2", "9620000399"), ("VOL2", "9620000400") })
        {
            var buyer = await LoginPhone(phone, "Offer Buyer");
            var addr = await AddAddress(buyer, state: "33");
            async Task Fill() { await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 }); await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 }); }
            await Fill();
            var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = code });
            Assert.Null(q.Json["coupon"]!["error"]);
            var off = q.Json["coupon"]!["discount"]!.GetValue<long>();
            Assert.Equal((a + b) / 10, off);
            var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = code, expected_total = q.Json["summary"]!["grand_total"]!.GetValue<long>() });
            Assert.True(r.Status == 201, r.ToString());
            var orderId = r.Json["order"]!["id"]!.GetValue<string>();
            Assert.Equal(q.Json["summary"]!["grand_total"]!.GetValue<long>(), r.Json["order"]!["grand_total"]!.GetValue<long>());
            Assert.Equal(off, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(platform_discount), 0) FROM sub_orders WHERE order_id = @orderId", new { orderId }));   // the split adds up to the paise
            Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT used_count FROM coupons WHERE code = @code", new { code }));
            Assert.Equal(200, (await buyer.Post($"/api/orders/{orderId}/cancel", new { reason = "Ordered by mistake" })).Status);
            Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT used_count FROM coupons WHERE code = @code", new { code }));   // cancelling gives the use back
            await Fill();
            q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = code });
            Assert.Null(q.Json["coupon"]!["error"]);
        }
    }

    [Fact]
    public async Task Automatic_volume_offer_competes_with_other_automatic_coupons()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000401", "autovol-shirt");
        await Refresh(prodA);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { auto_discounts = new { enabled = true } })).Status);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "AUTO10B", description = "", kind = "percent", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true })).Status);
        var made = await admin.Post("/api/admin/coupons", new { code = "AUTOVOL20", description = "", kind = "volume", value = 20, buy_qty = 2, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = true });
        Assert.True(made.Status == 201, made.ToString());
        var buyer = await LoginPhone("9620000401", "Auto Volume Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var price = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @id", new { id = varA });
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        var q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" });
        Assert.Equal("AUTO10B", q.Json["coupon"]!["code"]!.GetValue<string>());        // one unit: the volume offer does not apply yet
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        q = await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" });
        Assert.Equal("AUTOVOL20", q.Json["coupon"]!["code"]!.GetValue<string>());      // two units: the bigger saving wins
        Assert.Equal(price * 2 * 20 / 100, q.Json["coupon"]!["discount"]!.GetValue<long>());
    }

    private sealed record RoundItem(long LineTotal, long SellerDiscount, long PlatformDiscount, long Taxable, long Cgst, long Sgst, long Igst);

    private static async Task CheckRounding(string orderId, long expectPlatform, long expectSeller)
    {
        Assert.Equal(expectPlatform, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(platform_discount), 0) FROM sub_orders WHERE order_id = @orderId", new { orderId }));
        Assert.Equal(expectSeller, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(seller_discount), 0) FROM sub_orders WHERE order_id = @orderId", new { orderId }));
        var subs = await ApiFactory.DbQueryAsync<(Guid Id, long Total, long Platform, long Seller)>("SELECT id AS Id, total AS Total, platform_discount AS Platform, seller_discount AS Seller FROM sub_orders WHERE order_id = @orderId", new { orderId });
        foreach (var sub in subs)
        {
            var items = (await ApiFactory.DbQueryAsync<RoundItem>("SELECT line_total AS LineTotal, seller_discount AS SellerDiscount, platform_discount AS PlatformDiscount, taxable_value AS Taxable, cgst AS Cgst, sgst AS Sgst, igst AS Igst FROM order_items WHERE sub_order_id = @id", new { id = sub.Id })).ToList();
            Assert.Equal(sub.Platform, items.Sum(i => i.PlatformDiscount));
            Assert.Equal(sub.Seller, items.Sum(i => i.SellerDiscount));
            Assert.All(items, i => Assert.Equal(i.LineTotal - i.SellerDiscount, i.Taxable + i.Cgst + i.Sgst + i.Igst));   // tax splits exactly
            Assert.Equal(sub.Total, items.Sum(i => i.LineTotal - i.SellerDiscount));
        }
    }

    [Fact]
    public async Task Odd_discounts_on_a_multi_line_order_add_up_exactly()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000451", "round-shirt-a", "33KOVAI1234K1Z");
        var (varB, prodB, _) = await ShirtInStock("9400000452", "round-shirt-b", "33KOVAI9876K1Z");
        await Refresh(prodA); await Refresh(prodB);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "ODD3333", description = "", kind = "flat", value = 3333, min_order_paise = 0, per_user_limit = 5, is_active = true, show_on_checkout = false })).Status);
        var owner = await LoginPhone("9400000451", "Round Owner");
        Assert.Equal(201, (await owner.Post("/api/seller/coupons", new { code = "ODD3331", kind = "flat", value = 3331, per_user_limit = 5 })).Status);
        var buyer = await LoginPhone("9620000451", "Rounding Buyer");
        foreach (var (state, pin, city) in new[] { ("33", "600028", "Chennai"), ("29", "570002", "Mysuru") })     // inside the state (CGST+SGST) and outside (IGST)
        {
            var addr = await AddAddress(buyer, state, pin, city);
            foreach (var (code, plat, sell) in new[] { ("ODD3333", 3333L, 0L), ("ODD3331", 0L, 3331L) })
            {
                await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 2 });
                await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });
                var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = code });
                Assert.True(r.Status == 201, r.ToString());
                await CheckRounding(r.Json["order"]!["id"]!.GetValue<string>(), plat, sell);
            }
        }
    }

    [Fact]
    public async Task Staff_can_make_a_batch_of_single_use_codes_from_a_coupon()
    {
        var admin = await Admin();
        var made = await admin.Post("/api/admin/coupons", new { code = "SPRING10", description = "", kind = "percent", value = 1000, max_discount_paise = 50000, min_order_paise = 0, usage_limit = 500, per_user_limit = 1, is_active = true, show_on_checkout = true });
        Assert.True(made.Status == 201, made.ToString());
        var cid = made.Json["id"]!.GetValue<string>();
        var r = await admin.Post($"/api/admin/coupons/{cid}/generate", new { count = 5, prefix = "mail" });
        Assert.True(r.Status == 201, r.ToString());
        var codes = r.Json["codes"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Equal(5, codes.Distinct().Count()); Assert.All(codes, c => { Assert.StartsWith("MAIL", c); Assert.Equal(10, c.Length); });
        var rows = await ApiFactory.DbQueryAsync<(string Code, int? Limit, int Value, bool OnList)>("SELECT code AS Code, usage_limit AS `Limit`, value AS Value, show_on_checkout AS OnList FROM coupons WHERE code LIKE 'MAIL%' OR code = 'SPRING10'");
        Assert.All(rows.Where(x => x.Code.StartsWith("MAIL")), x => { Assert.Equal(1, x.Limit); Assert.Equal(1000, x.Value); Assert.False(x.OnList); });
        Assert.Equal(500, rows.First(x => x.Code == "SPRING10").Limit);
        Assert.Equal("invalid_count", (await admin.Post($"/api/admin/coupons/{cid}/generate", new { count = 201, prefix = "mail" })).ErrorCode);
        Assert.Equal("invalid_prefix", (await admin.Post($"/api/admin/coupons/{cid}/generate", new { count = 1, prefix = "a!" })).ErrorCode);
        Assert.Equal(404, (await admin.Post($"/api/admin/coupons/{Guid.Empty}/generate", new { count = 1, prefix = "mail" })).Status);
        var nobody = await LoginPhone("9770000081", "Nobody");
        Assert.Equal(403, (await nobody.Post($"/api/admin/coupons/{cid}/generate", new { count = 1, prefix = "mail" })).Status);
    }

    [Fact]
    public async Task Staff_notes_on_an_order_are_private_to_staff()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000305", "notes-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000091", "Note Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var oid = o.Json["order"]!["id"]!.GetValue<string>();
        var url = $"/api/admin/orders/{oid}/notes";
        Assert.Empty((await admin.Get(url)).Json["items"]!.AsArray());
        var r = await admin.Post(url, new { note = "  Customer called,   wants the   parcel before Friday " });
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal("Customer called, wants the parcel before Friday", r.Json["note"]!.GetValue<string>());
        await admin.Post(url, new { note = "Told the seller" });
        var items = (await admin.Get(url)).Json["items"]!.AsArray();
        Assert.Equal(2, items.Count); Assert.Equal("Told the seller", items[1]!["note"]!.GetValue<string>()); Assert.NotEmpty(items[0]!["author"]!.GetValue<string>());
        Assert.Equal("invalid_note", (await admin.Post(url, new { note = "   " })).ErrorCode);
        Assert.Equal(422, (await admin.Post(url, new { note = new string('x', 1001) })).Status);
        Assert.Equal(404, (await admin.Post($"/api/admin/orders/{Guid.Empty}/notes", new { note = "hi" })).Status);
        Assert.Equal(403, (await buyer.Get(url)).Status); Assert.Equal(403, (await buyer.Post(url, new { note = "sneaky" })).Status);
        Assert.DoesNotContain("Customer called", (await buyer.Get($"/api/orders/{oid}")).ToString());
        Assert.Equal(2, (await admin.Get(url)).Json["items"]!.AsArray().Count);
    }

    [Fact]
    public async Task Review_reminder_goes_once_per_delivered_package_that_is_not_reviewed()
    {
        var admin = await Admin();
        var (variantId, productId, slug) = await ShirtInStock("9400000306", "remind-shirt");
        await Refresh(productId);
        var a = await LoginPhone("9770000101", "Reminder A"); var b = await LoginPhone("9770000102", "Reminder B"); var c = await LoginPhone("9770000103", "Reminder C");
        async Task<string> Order(dynamic who, int daysAgo)
        {
            var addr = await AddAddress(who, state: "33");
            await who.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            var o = await who.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(o.Status == 201, o.ToString());
            var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
            await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'delivered', delivered_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL @d DAY) WHERE id = @sid", new { d = daysAgo, sid });
            return sid;
        }
        var sa = await Order(a, 6); var sb = await Order(b, 1); var sc = await Order(c, 6);
        await ApiFactory.DbExecAsync("INSERT INTO reviews (id, product_id, user_id, sub_order_id, verified, rating, title, body, status, seller_reply, helpful_count, created_at, updated_at) SELECT UUID(), @productId, @uid, @sc, 1, 5, 'Good', 'Fits well', 'published', '', 0, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)", new { productId, uid = Guid.Parse(c.Id), sc });
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        var notify = scope.ServiceProvider.GetRequiredService<ICatalogNotifyBAL>();
        Task<int> Run() => ReviewReminders.SendDueAsync(db, notify);
        async Task<long> Count(string who) => await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE user_id = @uid AND event = 'review_reminder' AND channel = 'inapp'", new { uid = Guid.Parse(who) });
        Assert.Equal(0, await Run()); Assert.Equal(0, await Count(a.Id));
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { review_reminders = new { enabled = true, after_days = 5, max_age_days = 30 } })).Status);
        Assert.Equal(1, await Run());
        Assert.Equal(1, await Count(a.Id)); Assert.Equal(0, await Count(b.Id)); Assert.Equal(0, await Count(c.Id));
        Assert.EndsWith("#reviews", await db.ExecuteScalarAsync<string>("SELECT link FROM notifications WHERE user_id = @uid AND event = 'review_reminder'", new { uid = Guid.Parse(a.Id) }));
        Assert.Equal(0, await Run());
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET delivered_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 6 DAY) WHERE id = @sb", new { sb });
        Assert.Equal(200, (await b.Patch("/api/auth/me", new { email = "reviewer@example.in" })).Status);
        Assert.Equal(200, (await admin.Put("/api/admin/integrations/email", new { values = new { host = "smtp.example.in", from_address = "orders@example.in" }, enabled = true, password = AdminPassword })).Status);
        Assert.Equal(1, await Run()); Assert.Equal(1, await Count(b.Id));
        var mail = await db.QueryAsync<string>("SELECT body FROM notifications WHERE user_id = @uid AND event = 'review_reminder' AND channel = 'email'", new { uid = Guid.Parse(b.Id) });
        Assert.Single(mail); Assert.Contains("#reviews", mail.Single()); // email goes too, with the review link
    }

    [Fact]
    public async Task Seller_can_set_own_free_delivery_amount_within_admin_bounds()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000307", "own-free-shirt");
        await Refresh(productId);
        var seller = await LoginPhone("9400000307", "Kovai Owner");
        var buyer = await LoginPhone("9770000111", "Own Free Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        async Task<(long Ship, long Gap)> Quote()
        {
            var g = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["groups"]![0]!;
            return (g["shipping_fee"]!.GetValue<long>(), g["free_shipping_gap"]!.GetValue<long>());
        }
        Task<Res> Prefs(object value) => seller.Put("/api/seller/preferences", value);
        var (baseShip, baseGap) = await Quote();
        Assert.Equal("seller_shipping_off", (await Prefs(new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 20000 })).ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { enabled = true, min_paise = 0, max_paise = 5000000 } })).Status);
        Assert.Equal("threshold_out_of_range", (await Prefs(new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 6000000 })).ErrorCode);
        Assert.Equal(5000000, (await seller.Get("/api/seller/preferences")).Json["free_shipping_bounds"]!["max_paise"]!.GetValue<long>());
        var big = await Prefs(new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 5000000 });
        Assert.True(big.Status == 200, big.ToString());
        Assert.Equal(5000000, big.Json["free_shipping_threshold_paise"]!.GetValue<long>());
        async Task<long> PdpAmount() => (await buyer.Get("/api/catalog/products/own-free-shirt")).Json["seller"]!["free_shipping_threshold_paise"]!.GetValue<long>();
        Assert.Equal(5000000, await PdpAmount()); // the product page shows this seller's own amount
        var (s1, g1) = await Quote(); Assert.True(s1 > 0 && g1 > 0, $"ship {s1} gap {g1}");
        var zero = await Prefs(new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 0 });
        Assert.Equal(200, zero.Status);
        var (s2, g2) = await Quote(); Assert.Equal(0, s2); Assert.Equal(0, g2);
        var keep = await Prefs(new { dispatch_days = 2, holiday_mode = false });
        Assert.Equal(0, keep.Json["free_shipping_threshold_paise"]!.GetValue<long>());
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { min_paise = 4000000 } })).Status);
        Assert.True((await Quote()).Ship > 0);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { enabled = false } })).Status);
        Assert.Equal((baseShip, baseGap), await Quote());
        Assert.NotEqual(5000000, await PdpAmount()); // module off: the marketplace amount again
        Assert.Equal(200, (await Prefs(new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 0 })).Status); // the stored value sent back while off is fine
        Assert.Null((await seller.Get("/api/seller/preferences")).Json["free_shipping_bounds"]);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { enabled = true, min_paise = 0 } })).Status);
        var cleared = await Prefs(new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = (long?)null });
        Assert.Equal(200, cleared.Status); Assert.Null(cleared.Json["free_shipping_threshold_paise"]);
        Assert.Equal((baseShip, baseGap), await Quote());
    }

    [Fact]
    public async Task Ship_reminder_goes_once_to_the_seller_of_a_confirmed_package_that_has_not_shipped()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000311", "ship-remind-shirt");
        await Refresh(productId);
        var a = await LoginPhone("9770000141", "Ship Reminder A");
        async Task<string> Order(string status, int hoursAgo)
        {
            var addr = await AddAddress(a, state: "33");
            await a.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            var o = await a.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(o.Status == 201, o.ToString());
            var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
            await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = @status, confirmed_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL @h HOUR) WHERE id = @sid", new { status, h = hoursAgo, sid });
            return sid;
        }
        var s1 = await Order("confirmed", 30); var s2 = await Order("packed", 2); var s3 = await Order("shipped", 40);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        var notify = scope.ServiceProvider.GetRequiredService<ICatalogNotifyBAL>();
        Task<int> Run() => ShipReminders.SendDueAsync(db, notify);
        async Task<long> Count() => await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE event = 'seller_ship_reminder' AND channel = 'inapp'", new { });
        Assert.Equal(0, await Run()); Assert.Equal(0, await Count());
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { ship_reminders = new { enabled = true, after_hours = 24, max_age_days = 14 } })).Status);
        var owner = await LoginPhone("9400000311", "Ship Owner");
        Assert.Equal(200, (await owner.Patch("/api/auth/me", new { email = "shipowner@example.in" })).Status);
        Assert.Equal(200, (await admin.Put("/api/admin/integrations/email", new { values = new { host = "smtp.example.in", from_address = "orders@example.in" }, enabled = true, password = AdminPassword })).Status);
        Assert.Equal(1, await Run()); Assert.Equal(1, await Count()); // only the confirmed package from 30 hours ago
        var mail = await db.QueryAsync<string>("SELECT body FROM notifications WHERE event = 'seller_ship_reminder' AND channel = 'email'", new { });
        Assert.Single(mail); Assert.Contains("/seller/orders/", mail.Single()); // the seller gets an email too
        Assert.Equal(0, await Run());
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET confirmed_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 25 HOUR) WHERE id = @s2", new { s2 });
        Assert.Equal(1, await Run()); Assert.Equal(2, await Count());
    }

    [Fact]
    public async Task Delivery_agent_writes_proposals_and_nothing_happens_until_staff_approve()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000312", "agent-delivery-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000201", "Agent Buyer");
        async Task<string> Order(string status, int hoursAgo)
        {
            var addr = await AddAddress(buyer, state: "33");
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(o.Status == 201, o.ToString());
            var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
            await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = @status, confirmed_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL @h HOUR), shipped_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL @h HOUR), tracking_number = '' WHERE id = @sid", new { status, h = hoursAgo, sid });
            return sid;
        }
        var late = await Order("confirmed", 30); var veryLate = await Order("confirmed", 9 * 24); var untracked = await Order("shipped", 20); await Order("confirmed", 2);
        async Task<JsonObject> Run() => (await admin.Post("/api/admin/agents/run", new { })).Json["new"]!.AsObject();
        Task<JsonArray> Items(string q = "pending") => admin.Get("/api/admin/agents/proposals?status=" + q).ContinueWith(t => t.Result.Json["items"]!.AsArray());
        Assert.Equal(0, (await Run())["delivery"]!.GetValue<int>()); // off by default
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { enabled = true, delivery_enabled = true })).Status);
        Assert.Equal(400, (await admin.Put("/api/admin/agents/settings", new { delivery_nudge_hours = 0 })).Status);
        var ovr = await admin.Get("/api/admin/agents"); Assert.True(ovr.Status == 200, ovr.ToString()); var ov = ovr.Json;
        Assert.Equal("delivery", ov["agents"]![0]!["key"]!.GetValue<string>()); Assert.True(ov["agents"]![0]!["enabled"]!.GetValue<bool>());
        Assert.Equal(3, (await Run())["delivery"]!.GetValue<int>());
        Assert.Equal(0, (await Run())["delivery"]!.GetValue<int>()); // never written twice
        var items = await Items();
        string Id(string kind) => items.Single(x => x!["kind"]!.GetValue<string>() == kind)!["id"]!.GetValue<string>();
        Assert.Equal(["cancel_package", "nudge_seller", "nudge_tracking"], items.Select(x => x!["kind"]!.GetValue<string>()).Order().ToList());
        Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE event IN ('seller_ship_reminder','seller_tracking_reminder')"));
        var shopper = await LoginPhone("9770000202", "Not Staff");
        Assert.Equal(403, (await shopper.Post($"/api/admin/agents/proposals/{Id("nudge_seller")}/approve", new { })).Status);
        var nid = Id("nudge_seller"); var tid = Id("nudge_tracking"); var cancelId = Id("cancel_package");
        var ok = await admin.Post($"/api/admin/agents/proposals/{nid}/approve", new { });
        Assert.Equal(200, ok.Status); Assert.Equal("done", ok.Json["status"]!.GetValue<string>());
        Assert.Equal(409, (await admin.Post($"/api/admin/agents/proposals/{nid}/approve", new { })).Status);
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE event = 'seller_ship_reminder' AND channel = 'inapp'"));
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{tid}/approve", new { })).Status);
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE event = 'seller_tracking_reminder' AND channel = 'inapp'"));
        // reject: nothing is cancelled and it is not proposed again
        Assert.Equal("rejected", (await admin.Post($"/api/admin/agents/proposals/{cancelId}/reject", new { })).Json["status"]!.GetValue<string>());
        Assert.Equal(0, (await Run())["delivery"]!.GetValue<int>());
        Assert.Equal("confirmed", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @veryLate", new { veryLate }));
        // stale: the package shipped before staff looked
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'shipped', tracking_number = 'AWB1' WHERE id = @late", new { late });
        await ApiFactory.DbExecAsync("INSERT INTO agent_proposals (id, agent, kind, dedupe_key, summary, details, params, permission, status, result, created_at) VALUES (UUID(), 'delivery', 'nudge_seller', 'nudge_seller:stale', 'x', '[]', JSON_OBJECT('sub_id', @late), 'orders', 'pending', '{}', UTC_TIMESTAMP(6))", new { late });
        var staleId = (await Items()).Single()!["id"]!.GetValue<string>();
        Assert.Equal(409, (await admin.Post($"/api/admin/agents/proposals/{staleId}/approve", new { })).Status);
        Assert.Single(await Items("expired"));
        // approving a cancel runs the real cancel and refund
        await ApiFactory.DbExecAsync("INSERT INTO agent_proposals (id, agent, kind, dedupe_key, summary, details, params, permission, status, result, created_at) VALUES (UUID(), 'delivery', 'cancel_package', 'cancel_package:manual', 'x', '[]', JSON_OBJECT('sub_id', @veryLate, 'reason', 'Test cancel'), 'orders', 'pending', '{}', UTC_TIMESTAMP(6))", new { veryLate });
        var cid = (await Items()).Single()!["id"]!.GetValue<string>();
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{cid}/approve", new { })).Status);
        Assert.Equal("cancelled", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @veryLate", new { veryLate }));
        Assert.True(await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM audit_logs WHERE action = 'agent.delivery.nudge_seller'") >= 1);
    }

    [Fact]
    public async Task Order_update_agent_proposes_a_delay_notice_and_the_customer_hears_only_after_approval()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000313", "agent-orderupdate-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000203", "Update Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'shipped', shipped_at = UTC_TIMESTAMP(6), tracking_number = 'AWB7', expected_delivery_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 30 HOUR) WHERE id = @sid", new { sid });
        async Task<JsonObject> Run() => (await admin.Post("/api/admin/agents/run", new { })).Json["new"]!.AsObject();
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { enabled = true })).Status);
        Assert.Equal(0, (await Run())["orderupdate"]!.GetValue<int>()); // its own switch is off
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { orderupdate_enabled = true })).Status);
        Assert.Equal(1, (await Run())["orderupdate"]!.GetValue<int>());
        Assert.Equal(0, (await Run())["orderupdate"]!.GetValue<int>());
        var p = (await admin.Get("/api/admin/agents/proposals?agent=orderupdate")).Json["items"]![0]!;
        Assert.Equal("delay_notice", p["kind"]!.GetValue<string>());
        Task<long> Heard() => ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE event = 'order_delay' AND channel = 'inapp'");
        Assert.Equal(0, await Heard());
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{p["id"]!.GetValue<string>()}/approve", new { })).Status);
        Assert.Equal(1, await Heard());
        // delivered before approval: skipped, nobody is messaged
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'delivered' WHERE id = @sid", new { sid });
        await ApiFactory.DbExecAsync("INSERT INTO agent_proposals (id, agent, kind, dedupe_key, summary, details, params, permission, status, result, created_at) VALUES (UUID(), 'orderupdate', 'delay_notice', 'delay_notice:manual', 'x', '[]', JSON_OBJECT('sub_id', @sid, 'expected', '1 Jan'), 'orders', 'pending', '{}', UTC_TIMESTAMP(6))", new { sid });
        var pid = (await admin.Get("/api/admin/agents/proposals")).Json["items"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(409, (await admin.Post($"/api/admin/agents/proposals/{pid}/approve", new { })).Status);
        Assert.Equal(1, await Heard());
    }

    [Fact]
    public async Task Reorder_agent_asks_the_seller_to_restock_items_that_will_run_out()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000314", "agent-reorder-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000204", "Reorder Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.True((await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") })).Status == 201);
        await ApiFactory.DbExecAsync("UPDATE variants SET stock = 4 WHERE id = @variantId", new { variantId });
        async Task<JsonObject> Run() => (await admin.Post("/api/admin/agents/run", new { })).Json["new"]!.AsObject();
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { enabled = true, reorder_cover_days = 180, reorder_min_sold = 1 })).Status);
        Assert.Equal(0, (await Run())["reorder"]!.GetValue<int>()); // its switch is off
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { reorder_enabled = true })).Status);
        Assert.Equal(1, (await Run())["reorder"]!.GetValue<int>());
        Assert.Equal(0, (await Run())["reorder"]!.GetValue<int>());
        var p = (await admin.Get("/api/admin/agents/proposals?agent=reorder")).Json["items"]![0]!;
        Assert.Equal("request_restock", p["kind"]!.GetValue<string>()); Assert.Contains("4 left", p["summary"]!.GetValue<string>());
        Task<long> Heard() => ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE event = 'seller_restock' AND channel = 'inapp'");
        Assert.Equal(0, await Heard());
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{p["id"]!.GetValue<string>()}/approve", new { })).Status);
        Assert.Equal(1, await Heard());
        // stock topped up before approval: nothing is sent
        await ApiFactory.DbExecAsync("INSERT INTO agent_proposals (id, agent, kind, dedupe_key, summary, details, params, permission, status, result, created_at) VALUES (UUID(), 'reorder', 'request_restock', 'request_restock:manual', 'x', '[]', JSON_OBJECT('variant_id', @variantId, 'item', 'Shirt', 'stock', '4', 'sold', '12', 'days', '30', 'left', '10', 'suggest', '5'), 'orders', 'pending', '{}', UTC_TIMESTAMP(6))", new { variantId });
        await ApiFactory.DbExecAsync("UPDATE variants SET stock = 50 WHERE id = @variantId", new { variantId });
        var pid = (await admin.Get("/api/admin/agents/proposals")).Json["items"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(409, (await admin.Post($"/api/admin/agents/proposals/{pid}/approve", new { })).Status);
        Assert.Equal(1, await Heard());
        // plenty of stock for the cover period: nothing proposed
        await ApiFactory.DbExecAsync("UPDATE variants SET stock = 400 WHERE id = @variantId", new { variantId });
        Assert.Equal(0, (await Run())["reorder"]!.GetValue<int>());
    }

    [Fact]
    public async Task Marketing_agent_proposes_a_coupon_for_a_slow_category_and_approval_creates_it()
    {
        var admin = await Admin();
        var (_, productId, _) = await ShirtInStock("9400000315", "agent-marketing-shirt");
        await Refresh(productId);
        async Task<JsonObject> Run() => (await admin.Post("/api/admin/agents/run", new { })).Json["new"]!.AsObject();
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { enabled = true, marketing_min_items = 1, marketing_max_sold = 5 })).Status);
        Assert.Equal(0, (await Run())["marketing"]!.GetValue<int>()); // its switch is off
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { marketing_enabled = true })).Status);
        Assert.True((await Run())["marketing"]!.GetValue<int>() >= 1);
        Assert.Equal(0, (await Run())["marketing"]!.GetValue<int>());
        var p = (await admin.Get("/api/admin/agents/proposals?agent=marketing")).Json["items"]![0]!;
        Assert.Equal("create_coupon", p["kind"]!.GetValue<string>());
        Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM coupons WHERE description LIKE '% off %'"));
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{p["id"]!.GetValue<string>()}/approve", new { })).Status);
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM coupons WHERE description LIKE '% off %' AND kind = 'percent' AND funded_by = 'platform' AND category_id IS NOT NULL AND ends_at > UTC_TIMESTAMP()"));
    }

    [Fact]
    public async Task Listing_agent_approves_clean_listings_and_sends_back_bad_ones()
    {
        var admin = await Admin();
        var (_, p1, _) = await ShirtInStock("9400000316", "agent-listing-a");
        var (_, p2, _) = await ShirtInStock("9400000317", "agent-listing-b", "33KOVAI1235K1Z");
        await ApiFactory.DbExecAsync("UPDATE products SET status = 'pending'");
        await ApiFactory.DbExecAsync("UPDATE products SET description = 'Call me on 9876543210 for a cheaper price' WHERE id = @p2", new { p2 });
        async Task<JsonObject> Run() => (await admin.Post("/api/admin/agents/run", new { })).Json["new"]!.AsObject();
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { enabled = true })).Status);
        Assert.Equal(0, (await Run())["listing"]!.GetValue<int>());
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { listing_enabled = true })).Status);
        var made = (await Run())["listing"]!.GetValue<int>();
        Assert.True(made >= 2); Assert.Equal(0, (await Run())["listing"]!.GetValue<int>());
        var items = (await admin.Get("/api/admin/agents/proposals?agent=listing")).Json["items"]!.AsArray();
        var bad = items.First(i => i!["kind"]!.GetValue<string>() == "reject_listing")!;
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{bad["id"]!.GetValue<string>()}/approve", new { })).Status);
        Assert.True(await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM products WHERE status = 'rejected'") >= 1);
    }

    [Fact]
    public async Task Support_agent_drafts_a_first_reply_and_staff_approval_sends_it()
    {
        var admin = await Admin();
        var a = await LoginPhone("9770000207", "Ticket Buyer");
        var r = await a.Post("/api/support/tickets", new { category = "order", subject = "Where is my parcel", message = "It has been a week with no update." });
        Assert.Equal(201, r.Status);
        await ApiFactory.DbExecAsync("UPDATE support_tickets SET created_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 10 HOUR)");
        await ApiFactory.DbExecAsync("UPDATE ticket_messages SET created_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 10 HOUR)");
        async Task<JsonObject> Run() => (await admin.Post("/api/admin/agents/run", new { })).Json["new"]!.AsObject();
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { enabled = true })).Status);
        Assert.Equal(0, (await Run())["support"]!.GetValue<int>());
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { support_enabled = true })).Status);
        Assert.Equal(1, (await Run())["support"]!.GetValue<int>());
        Assert.Equal(0, (await Run())["support"]!.GetValue<int>());
        var p = (await admin.Get("/api/admin/agents/proposals?agent=support")).Json["items"]![0]!;
        Assert.Equal("reply_ticket", p["kind"]!.GetValue<string>());
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM ticket_messages"));
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{p["id"]!.GetValue<string>()}/approve", new { })).Status);
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM ticket_messages WHERE author_role = 'staff' AND body LIKE 'Hi Ticket,%'"));
    }

    [Fact]
    public async Task Assistant_agent_proposes_a_weekly_digest_and_approval_sends_it_to_the_approver()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000318", "agent-assistant-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000208", "Digest Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Equal(201, (await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") })).Status);
        async Task<JsonObject> Run() => (await admin.Post("/api/admin/agents/run", new { })).Json["new"]!.AsObject();
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { enabled = true })).Status);
        Assert.Equal(0, (await Run())["assistant"]!.GetValue<int>());
        Assert.Equal(200, (await admin.Put("/api/admin/agents/settings", new { assistant_enabled = true })).Status);
        Assert.Equal(1, (await Run())["assistant"]!.GetValue<int>());
        Assert.Equal(0, (await Run())["assistant"]!.GetValue<int>()); // one per week
        var p = (await admin.Get("/api/admin/agents/proposals?agent=assistant")).Json["items"]![0]!;
        Assert.Equal("send_digest", p["kind"]!.GetValue<string>()); Assert.Contains("1 orders", p["summary"]!.GetValue<string>());
        Task<long> Heard() => ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE event = 'assistant_digest' AND channel = 'inapp' AND body LIKE '%Sales, last 7 days: 1 orders%'");
        Assert.Equal(0, await Heard());
        Assert.Equal(200, (await admin.Post($"/api/admin/agents/proposals/{p["id"]!.GetValue<string>()}/approve", new { })).Status);
        Assert.Equal(1, await Heard());
    }

    [Fact]
    public async Task Bought_together_lists_products_from_the_same_orders_and_is_off_by_default()
    {
        var admin = await Admin();
        var (v1, p1, _) = await ShirtInStock("9400000321", "together-shirt-a");
        var (v2, p2, _) = await ShirtInStock("9400000322", "together-shirt-b", "33KOVAI1235K1Z");
        await Refresh(p1); await Refresh(p2);
        var buyer = await LoginPhone("9770000151", "Together Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = v1, qty = 1 });
        await buyer.Post("/api/cart/items", new { variant_id = v2, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        async Task<List<string>> Together(string slug) =>
            (await buyer.Get($"/api/catalog/products/{slug}")).Json["bought_together"]!.AsArray().Select(c => c!["slug"]!.GetValue<string>()).ToList();
        Assert.Empty(await Together("together-shirt-a")); // switched off
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { bought_together = new { enabled = true, max_items = 4 } })).Status);
        Assert.Equal(["together-shirt-b"], await Together("together-shirt-a"));
        Assert.Equal(["together-shirt-a"], await Together("together-shirt-b"));
    }

    [Fact]
    public async Task Tier_free_delivery_waives_shipping_for_silver_and_gold_members()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000331", "tier-free-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000161", "Tier Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        async Task<(long Cart, long Quote)> Ship() => (
            (await buyer.Get("/api/cart")).Json["summary"]!["shipping_total"]!.GetValue<long>(),
            (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["summary"]!["shipping_total"]!.GetValue<long>());
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { enabled = true, min_paise = 0, max_paise = 5000000 } })).Status);
        var owner = await LoginPhone("9400000331", "Tier Owner");
        Assert.Equal(200, (await owner.Put("/api/seller/preferences", new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 5000000 })).Status); // the shirt must pay delivery
        var baseline = await Ship();
        Assert.True(baseline.Cart > 0 && baseline.Cart == baseline.Quote, baseline.ToString());
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, tier_silver_points = 500, tier_gold_points = 2000, silver_free_delivery = true } })).Status);
        Assert.Equal(baseline, await Ship()); // still a plain member
        await ApiFactory.DbExecAsync("INSERT INTO loyalty_ledger (id, user_id, kind, points, note, created_at) VALUES (UUID(), @uid, 'earn', 600, 'test', UTC_TIMESTAMP(6))", new { uid = buyer.Id });
        Assert.Equal((0L, 0L), await Ship()); // silver
        Assert.True((await buyer.Get("/api/loyalty")).Json["free_delivery"]!.GetValue<bool>()); // the rewards page can say so
        var est = (await buyer.Get($"/api/catalog/delivery-estimate?variant_id={variantId}&pincode=641001")).Json;
        Assert.True(est["member_free_delivery"]!.GetValue<bool>()); Assert.Equal(0, est["delivery_fee_paise"]!.GetValue<long>()); // the product page agrees
        var visitor = (await Factory.CreateClient().GetFromJsonAsync<JsonObject>($"/api/catalog/delivery-estimate?variant_id={variantId}&pincode=641001"))!;
        Assert.True(visitor["delivery_fee_paise"]!.GetValue<long>() > 0); // a visitor still sees the fee
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, silver_free_delivery = false, gold_free_delivery = true } })).Status);
        Assert.Equal(baseline, await Ship()); // silver no longer has it, gold only
        Assert.False((await buyer.Get("/api/loyalty")).Json["free_delivery"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Review_bonus_points_once_per_delivered_package_only_for_a_real_review()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000341", "review-bonus-shirt");
        await Refresh(productId);
        var a = await LoginPhone("9770000171", "Review Bonus A");
        var addr = await AddAddress(a, state: "33");
        await a.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await a.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'delivered', delivered_at = UTC_TIMESTAMP(6) WHERE id = @sid", new { sid });
        const string text = "Works well, fits true to size and the cotton feels good.";
        async Task<int> Put(string body, int rating = 5) => (await a.Put("/api/catalog/products/review-bonus-shirt/reviews", new { rating, title = "Good", body })).Status;
        async Task<long> Balance() => (await a.Get("/api/loyalty")).Json["balance"]!.GetValue<long>();
        Assert.True(await Put(text) is 200 or 201); Assert.Equal(0, await Balance()); // switched off
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, review_points = 25, review_min_chars = 30 } })).Status);
        Assert.True(await Put("Nice") is 200 or 201); Assert.Equal(0, await Balance()); // too short
        Assert.True(await Put(text) is 200 or 201); Assert.Equal(25, await Balance());
        Assert.True(await Put(text + " Edited.", 4) is 200 or 201); Assert.Equal(25, await Balance()); // once
        Assert.StartsWith("Review bonus", (await a.Get("/api/loyalty")).Json["history"]![0]!["note"]!.GetValue<string>());
        Assert.Equal(200, (await a.Delete("/api/catalog/products/review-bonus-shirt/reviews")).Status); Assert.Equal(0, await Balance()); // deleting the review takes the bonus back
        Assert.True(await Put(text) is 200 or 201); Assert.Equal(0, await Balance()); // and writing it again does not pay twice
        var rid = await ApiFactory.DbScalarAsync<string>("SELECT CAST(id AS CHAR) FROM reviews WHERE sub_order_id = @sid", new { sid });
        Assert.Equal(200, (await admin.Post($"/api/admin/reviews/{rid}/hide", new { })).Status); Assert.Equal(0, await Balance()); // hidden: bonus taken back
        Assert.Equal(200, (await admin.Post($"/api/admin/reviews/{rid}/publish", new { })).Status); Assert.Equal(0, await Balance()); // and not paid twice
    }

    [Fact]
    public async Task Pincode_check_on_the_product_page_follows_the_same_delivery_rules_as_checkout()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000312", "pin-check-shirt");
        await Refresh(productId);
        var seller = await LoginPhone("9400000312", "Pin Owner");
        async Task<(long Fee, long From)> Est(string pin)
        {
            var j = (await Factory.CreateClient().GetFromJsonAsync<JsonObject>($"/api/catalog/delivery-estimate?variant_id={variantId}&pincode={pin}"))!;
            return (j["delivery_fee_paise"]!.GetValue<long>(), j["free_delivery_from_paise"]!.GetValue<long>());
        }
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { enabled = true, min_paise = 0, max_paise = 5000000 } })).Status);
        Assert.Equal(200, (await seller.Put("/api/seller/preferences", new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 5000000 })).Status); // the shirt must pay delivery
        var (baseFee, baseFrom) = await Est("560001"); Assert.True(baseFee > 0); Assert.Equal(5000000, baseFrom); // the seller's own amount
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { enabled = true, state_fees = "29:9000", remote_prefixes = "5600", remote_surcharge_paise = 6000 } })).Status);
        Assert.Equal(15000, (await Est("560001")).Fee); // state fee plus the remote-area surcharge
        Assert.Equal(baseFee, (await Est("600002")).Fee); // unlisted state, not remote
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { state_free_above = "29:1" } })).Status);
        // the seller's own amount still wins over the by-state amount
        Assert.Equal((15000L, 5000000L), await Est("560001"));
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { enabled = false } })).Status);
        Assert.Equal((0L, 1L), await Est("560001")); // now the by-state amount applies: this shirt ships free there
    }

    [Fact]
    public async Task Seller_orders_list_counts_open_orders_older_than_the_dispatch_time()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000313", "late-count-shirt");
        await Refresh(productId);
        var seller = await LoginPhone("9400000313", "Late Owner");
        var buyer = await LoginPhone("9770000150", "Late Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.Equal(201, o.Status);
        var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        var r = (await seller.Get("/api/seller/orders")).Json;
        Assert.Equal(0, r["late_count"]!.GetValue<int>()); var days = r["late_after_days"]!.GetValue<int>(); Assert.True(days >= 1);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET created_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL @d DAY) WHERE id = @sid", new { d = days + 1, sid });
        Assert.Equal(1, (await seller.Get("/api/seller/orders")).Json["late_count"]!.GetValue<int>());
        var staff = await Admin();
        Assert.Equal(1, (await staff.Get("/api/admin/dashboard")).Json["orders_late_to_ship"]!.GetValue<int>()); // staff see it too
        Assert.Equal(1, (await staff.Get("/api/admin/orders?late=1")).Json["total"]!.GetValue<int>()); // and can open the list behind that number
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/confirm")).Status);
        Assert.Equal(1, (await seller.Get("/api/seller/orders")).Json["late_count"]!.GetValue<int>());
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/pack")).Status);
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "AWB9" })).Status);
        Assert.Equal(0, (await seller.Get("/api/seller/orders")).Json["late_count"]!.GetValue<int>()); // shipped: no longer waiting on the seller
        Assert.Equal(0, (await staff.Get("/api/admin/dashboard")).Json["orders_late_to_ship"]!.GetValue<int>());
        Assert.Equal(0, (await staff.Get("/api/admin/orders?late=1")).Json["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task Order_again_puts_the_items_of_a_past_order_back_in_the_cart()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000310", "order-again-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000130", "Again Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 2 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.Equal(201, o.Status);
        var oid = o.Json["order"]!["id"]!.GetValue<string>();
        Assert.Empty((await buyer.Get("/api/cart")).Json["groups"]!.AsArray());
        var r = await buyer.Post($"/api/cart/reorder/{oid}", new { });
        Assert.Equal(1, r.Json["added"]!.GetValue<int>()); Assert.Empty(r.Json["skipped"]!.AsArray());
        Assert.Equal(2, r.Json["groups"]![0]!["lines"]![0]!["qty"]!.GetValue<int>());
        await buyer.Put("/api/cart/items", new { variant_id = variantId, qty = 0 });
        await ApiFactory.DbExecAsync("UPDATE variants SET stock = 0 WHERE id = @variantId", new { variantId });
        r = await buyer.Post($"/api/cart/reorder/{oid}", new { });
        Assert.Equal(0, r.Json["added"]!.GetValue<int>()); Assert.Equal("This item is out of stock", r.Json["skipped"]![0]!["reason"]!.GetValue<string>());
        var other = await LoginPhone("9770000131", "Other Buyer");
        Assert.Equal(404, (await other.Post($"/api/cart/reorder/{oid}", new { })).Status);
        Assert.Equal(404, (await buyer.Post($"/api/cart/reorder/{Guid.NewGuid()}", new { })).Status);
    }

    [Fact]
    public async Task Free_delivery_amount_can_differ_by_destination_state()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000309", "state-free-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000122", "State Free Buyer");
        var home = await AddAddress(buyer, state: "33");
        var other = await AddAddress(buyer, state: "29", pincode: "560001");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        async Task<long> Ship(string addr) => (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["groups"]![0]!["shipping_fee"]!.GetValue<long>();
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { enabled = true, state_free_above = "29:90000000" } })).Status);
        var high = await Ship(other); Assert.True(high > 0); // a very high amount in that state: the package pays
        Assert.Equal(0, await Ship(home)); // the other state keeps the marketplace amount (this package ships free there)
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { state_free_above = "29:1, 99 : 5, junk" } })).Status);
        Assert.Equal(0, await Ship(other)); Assert.Equal(0, await Ship(home));
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { enabled = false } })).Status);
        Assert.Equal(0, await Ship(other)); // switched off: the marketplace amount again
    }

    [Fact]
    public async Task Delivery_fee_can_differ_by_destination_state()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000308", "state-fee-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000121", "State Fee Buyer");
        var home = await AddAddress(buyer, state: "33");
        var other = await AddAddress(buyer, state: "29", pincode: "560001");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        async Task<(long Ship, long Total)> Quote(string addr)
        {
            var q = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json;
            return (q["groups"]![0]!["shipping_fee"]!.GetValue<long>(), q["summary"]!["grand_total"]!.GetValue<long>());
        }
        var (baseShip, _) = await Quote(other);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { seller_shipping = new { enabled = true, min_paise = 0, max_paise = 5000000 } })).Status);
        var seller = await LoginPhone("9400000308", "Kovai Owner");
        Assert.Equal(200, (await seller.Put("/api/seller/preferences", new { dispatch_days = 2, holiday_mode = false, free_shipping_threshold_paise = 5000000 })).Status); // the package must pay delivery
        var (paying, _) = await Quote(other); Assert.True(paying > 0);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { shipping_zones = new { enabled = true, state_fees = "29:9000, 99 : 1, junk" } })).Status);
        Assert.Equal(paying, (await Quote(home)).Ship); // state not listed: the marketplace fee
        var (ship, total) = await Quote(other); Assert.Equal(9000, ship);
        var r = await buyer.Post("/api/orders", new { address_id = other, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), expected_total = total });
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal(total, r.Json["order"]!["grand_total"]!.GetValue<long>());
    }

    [Fact]
    public async Task Unused_points_expire_after_expiry_days_oldest_first()
    {
        var admin = await Admin();
        var buyer = await LoginPhone("9770000191", "Expiry Buyer");
        var uid = Guid.Parse(buyer.Id);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, expiry_days = 30 } })).Status);
        async Task Row(string kind, int points, string note, int daysAgo) => await ApiFactory.DbExecAsync(
            "INSERT INTO loyalty_ledger (id, user_id, kind, points, note, created_at) VALUES (@id, @uid, @kind, @points, @note, @at)",
            new { id = Guid.NewGuid(), uid, kind, points, note, at = DateTime.UtcNow.AddDays(-daysAgo) });
        await Row("earn", 100, "old", 60); await Row("redeem", -30, "spent", 50); await Row("earn", 40, "recent", 5);
        var me = (await buyer.Get("/api/loyalty")).Json;
        Assert.Equal(40, me["balance"]!.GetValue<long>()); // 100 - 30 spent = 70 lapse; the recent 40 stays
        Assert.StartsWith("Points expired", me["history"]![0]!["note"]!.GetValue<string>());
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { expiry_days = 90 } })).Status);
        Assert.Equal(0, (await buyer.Get("/api/loyalty")).Json["expiring_soon"]!.GetValue<long>());
        await Row("earn", 15, "aging", 70);
        me = (await buyer.Get("/api/loyalty")).Json;
        Assert.Equal(15, me["expiring_soon"]!.GetValue<long>()); Assert.Equal(30, me["expiring_days"]!.GetValue<int>()); // 70 days old of 90: lapses in 20 days, inside the window
        Assert.Equal(55, me["balance"]!.GetValue<long>()); // lapses once
    }

    [Fact]
    public async Task Cod_is_blocked_after_repeated_undelivered_cash_packages()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000351", "cod-refused-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9770000201", "Refusing Buyer");
        var addr = await AddAddress(buyer, state: "33");
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { cod_risk = new { enabled = true, max_cod_paise = 0, new_account_max_cod_paise = 0, block_after_refused = 2 } })).Status);
        async Task<Res> Order(string method)
        {
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            return await buyer.Post("/api/orders", new { address_id = addr, payment_method = method, idempotency_key = Guid.NewGuid().ToString("N") });
        }
        for (var n = 0; n < 2; n++)
        {
            var r = await Order("cod");
            Assert.True(r.Status == 201, r.ToString());
            var sid = r.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
            await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'cancelled', cancel_reason = 'Returned to the seller by the courier (RTO)' WHERE id = @sid", new { sid });
        }
        var blocked = await Order("cod");
        Assert.Equal(400, blocked.Status); Assert.Equal("cod_risk", blocked.ErrorCode);
        Assert.NotEqual("cod_risk", (await Order("online")).ErrorCode); // paying online is never blocked by this rule
    }

    [Fact]
    public async Task Deal_countdown_can_be_switched_off_in_flash_sale_settings()
    {
        var admin = await Admin();
        var (variantId, productId, sellerId) = await ShirtInStock("9400000361", "countdown-shirt");
        await Refresh(productId);
        await ApiFactory.DbExecAsync(
            "INSERT INTO deals (id, seller_id, product_id, variant_id, kind, deal_price_paise, regular_price_paise, starts_at, ends_at, sold_qty, status, note) " +
            "VALUES (@id, @sellerId, @productId, @variantId, 'lightning', 100, 200, @s, @e, 0, 'active', '')",
            new { id = Guid.NewGuid(), sellerId, productId, variantId, s = DateTime.UtcNow.AddHours(-1), e = DateTime.UtcNow.AddHours(5) });
        var visitor = Factory.CreateClient();
        async Task<bool> Shown() => (await visitor.GetFromJsonAsync<JsonObject>("/api/catalog/products/countdown-shirt"))!["deal"]!["show_countdown"]!.GetValue<bool>();
        Assert.True(await Shown()); // on by default
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { flash_sales = new { show_countdown = false } })).Status);
        Assert.False(await Shown());
    }

    [Fact]
    public async Task Points_expiry_reminder_goes_out_once_per_window()
    {
        var admin = await Admin();
        var buyer = await LoginPhone("9770000211", "Reminder Buyer");
        var uid = Guid.Parse(buyer.Id);
        await ApiFactory.DbExecAsync("INSERT INTO loyalty_ledger (id, user_id, kind, points, note, created_at) VALUES (@id, @uid, 'earn', 15, 'aging', @at)",
            new { id = Guid.NewGuid(), uid, at = DateTime.UtcNow.AddDays(-70) });
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        var notify = scope.ServiceProvider.GetRequiredService<ICatalogNotifyBAL>();
        async Task<long> Mine() => await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM notifications WHERE user_id = @uid AND event = 'points_expiring' AND channel = 'inapp'", new { uid });
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, expiry_days = 90 } })).Status);
        Assert.Equal(0, await LoyaltyPoints.SendExpiryRemindersAsync(db, notify)); Assert.Equal(0, await Mine()); // reminder switched off
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { expiry_reminder = true } })).Status);
        Assert.True(await LoyaltyPoints.SendExpiryRemindersAsync(db, notify) >= 1); Assert.Equal(1, await Mine()); // 70 days old of 90: lapses in 20 days
        Assert.Equal(0, await LoyaltyPoints.SendExpiryRemindersAsync(db, notify)); Assert.Equal(1, await Mine()); // once per 30 day window
    }

    [Fact]
    public async Task Admin_loyalty_overview_shows_points_held_and_the_last_30_days()
    {
        var admin = await Admin();
        var buyer = await LoginPhone("9770000221", "Overview Buyer");
        var uid = Guid.Parse(buyer.Id);
        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { loyalty = new { enabled = true, point_value_paise = 100 } })).Status);
        var b = (await admin.Get("/api/admin/growth/loyalty")).Json;
        foreach (var (kind, pts, note, days) in new[] { ("earn", 100, "a", 2), ("redeem", -30, "b", 1), ("earn", 50, "old", 90), ("reverse", -20, "Points expired (not used within 30 days)", 3) })
            await ApiFactory.DbExecAsync("INSERT INTO loyalty_ledger (id, user_id, kind, points, note, created_at) VALUES (@id, @uid, @kind, @pts, @note, @at)",
                new { id = Guid.NewGuid(), uid, kind, pts, note, at = DateTime.UtcNow.AddDays(-days) });
        var me = (await admin.Get("/api/admin/growth/loyalty")).Json;
        long D(string k) => me[k]!.GetValue<long>() - b[k]!.GetValue<long>();
        Assert.Equal(100, D("points_held")); Assert.Equal(1, D("members_with_points")); Assert.Equal(10000, D("value_held_paise")); // 100 - 30 + 50 - 20
        Assert.Equal(100, D("earned_30d")); Assert.Equal(30, D("redeemed_30d")); Assert.Equal(20, D("expired_30d"));
        var mine = (await admin.Get($"/api/admin/growth/loyalty/{uid}")).Json;
        Assert.Equal(100, mine["balance"]!.GetValue<long>()); // one member's view for the customer page
        Assert.Equal(403, (await buyer.Get($"/api/admin/growth/loyalty/{uid}")).Status);
        Assert.Equal(403, (await buyer.Get("/api/admin/growth/loyalty")).Status); // staff only
    }

    [Fact]
    public async Task Gift_message_is_off_until_admin_allows_it_then_rides_on_the_order()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000611", "giftmsg-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000611", "Gift Msg Buyer");
        var addr = await AddAddress(buyer, state: "33");
        async Task<Res> Place(string msg)
        {
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            return await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), gift_message = msg });
        }
        Assert.False((await buyer.Get("/api/cart")).Json["checkout"]!["gift_message_enabled"]!.GetValue<bool>());
        var r = await Place("Happy birthday!");
        Assert.Equal(400, r.Status); Assert.Equal("gift_off", r.Json["error"]!["code"]!.GetValue<string>());
        r = await admin.Put("/api/admin/checkout", new { fees = new { gift_message_enabled = true, gift_message_max = 30 } });
        Assert.True(r.Status == 200, r.ToString());
        var chk = (await buyer.Get("/api/cart")).Json["checkout"]!;
        Assert.True(chk["gift_message_enabled"]!.GetValue<bool>()); Assert.Equal(30, chk["gift_message_max"]!.GetValue<int>());
        r = await Place(new string('x', 31));
        Assert.Equal(400, r.Status); Assert.Equal("gift_too_long", r.Json["error"]!["code"]!.GetValue<string>());
        r = await Place("  Happy   birthday, Meena!  ");
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal("Happy birthday, Meena!", r.Json["order"]!["ship_to"]!["gift_message"]!.GetValue<string>());
        Assert.Equal(400, (await admin.Put("/api/admin/checkout", new { fees = new { gift_message_max = 10 } })).Status);
    }

    [Fact]
    public async Task Category_size_guide_shows_on_the_product_page_and_is_inherited()
    {
        var admin = await Admin();
        var (_, productId, _) = await ShirtInStock("9400000612", "sizeguide-shirt");
        await Refresh(productId);
        var slug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @productId", new { productId });
        var parent = await ApiFactory.DbScalarAsync<Guid>("SELECT category_id FROM products WHERE id = @productId", new { productId });
        Assert.Null((await admin.Get($"/api/catalog/products/{slug}")).Json["size_guide"]);
        object Body(string name, string guide) => new { name, commission_bps = 1000, default_gst_bps = 500, size_guide = guide, return_window_days = 7 };

        var r = await admin.Put($"/api/admin/categories/{parent}", Body("Shirts", "Size|Chest (in)\n S |  38\nM|40\n\n"));
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal("Size | Chest (in)\nS | 38\nM | 40", r.Json["size_guide"]!.GetValue<string>());
        var guide = (await admin.Get($"/api/catalog/products/{slug}")).Json["size_guide"]!.AsArray();
        Assert.Equal(3, guide.Count); Assert.Equal("Chest (in)", guide[0]![1]!.GetValue<string>()); Assert.Equal("40", guide[2]![1]!.GetValue<string>());

        // the product moves to a sub-category without its own guide: the parent's guide still shows
        var child = Guid.NewGuid();
        await ApiFactory.DbExecAsync("INSERT INTO categories (id, parent_id, name, slug, image_url, commission_bps, default_gst_bps, position, is_active, required_details, return_window_days, min_return_window_days, created_at, updated_at) VALUES (@child, @parent, 'Formal', 'formal-sg', '', 1000, 500, 0, 1, CAST('[]' AS JSON), 7, 0, @now, @now)", new { child, parent, now = Now });
        await ApiFactory.DbExecAsync("UPDATE products SET category_id = @child WHERE id = @productId", new { child, productId });
        Assert.Equal(3, (await admin.Get($"/api/catalog/products/{slug}")).Json["size_guide"]!.AsArray().Count);
        Assert.Equal(200, (await admin.Put($"/api/admin/categories/{child}", Body("Formal", "Size|Waist\nL|34"))).Status);
        Assert.Equal("Waist", (await admin.Get($"/api/catalog/products/{slug}")).Json["size_guide"]![0]![1]!.GetValue<string>());

        foreach (var bad in new[] { "Size|Chest", "Size|Chest\nS" })
            Assert.Equal(400, (await admin.Put($"/api/admin/categories/{child}", Body("Formal", bad))).Status);
    }

    [Fact]
    public async Task Product_size_guide_beats_the_category_guide()
    {
        var admin = await Admin();
        var (seller, productId, _) = await ShirtInStock("9400000613", "ownguide-shirt");
        await Refresh(productId);
        var slug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @productId", new { productId });
        var cat = await ApiFactory.DbScalarAsync<Guid>("SELECT category_id FROM products WHERE id = @productId", new { productId });
        Assert.Equal(200, (await admin.Put($"/api/admin/categories/{cat}", new { name = "Shirts", commission_bps = 1000, default_gst_bps = 500, size_guide = "Size|Waist\nL|34", return_window_days = 7 })).Status);
        Assert.Equal("Waist", (await admin.Get($"/api/catalog/products/{slug}")).Json["size_guide"]![0]![1]!.GetValue<string>());
        await ApiFactory.DbExecAsync("UPDATE products SET size_guide = 'Size | Chest\nM | 40' WHERE id = @productId", new { productId });
        var g = (await admin.Get($"/api/catalog/products/{slug}")).Json["size_guide"]!.AsArray();
        Assert.Equal("Chest", g[0]![1]!.GetValue<string>()); Assert.Equal("40", g[1]![1]!.GetValue<string>());
    }

    [Fact]
    public async Task Minimum_order_blocks_small_orders_and_nudges_in_the_cart()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000614", "minorder-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000614", "Min Order Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var price = await ApiFactory.DbScalarAsync<long>("SELECT price_paise FROM variants WHERE id = @variantId", new { variantId });
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Equal(0, (await buyer.Get("/api/cart")).Json["checkout"]!["min_order_paise"]!.GetValue<long>());
        var r = await admin.Put("/api/admin/checkout", new { fees = new { min_order_paise = price + 5000 } });
        Assert.True(r.Status == 200, r.ToString());
        var hints = (await buyer.Get("/api/cart")).Json["hints"]!.AsArray().Select(h => h!.GetValue<string>()).ToList();
        Assert.Contains(hints, h => h.StartsWith("Minimum order is"));
        r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.Equal(400, r.Status); Assert.Equal("min_order", r.Json["error"]!["code"]!.GetValue<string>());
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
    }

    [Fact]
    public async Task Delivery_time_choice_is_off_until_admin_offers_it()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000615", "slot-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000615", "Slot Buyer");
        var addr = await AddAddress(buyer, state: "33");
        async Task<Res> Place(string slot)
        {
            await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            return await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), delivery_slot = slot });
        }
        var chk = (await buyer.Get("/api/cart")).Json["checkout"]!;
        Assert.False(chk["delivery_slots_enabled"]!.GetValue<bool>()); Assert.Empty(chk["delivery_slots"]!.AsArray());
        var r = await Place("Evening");
        Assert.Equal(400, r.Status); Assert.Equal("slot_off", r.Json["error"]!["code"]!.GetValue<string>());
        r = await admin.Put("/api/admin/checkout", new { fees = new { delivery_slots_enabled = true, delivery_slots = " Morning ;  Evening ; Morning;; " } });
        Assert.True(r.Status == 200, r.ToString());
        Assert.Equal(400, (await admin.Put("/api/admin/checkout", new { fees = new { delivery_slots = "Only one" } })).Status);
        var slots = (await buyer.Get("/api/cart")).Json["checkout"]!["delivery_slots"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Equal(new[] { "Morning", "Evening" }, slots);
        r = await Place("Night");
        Assert.Equal(400, r.Status); Assert.Equal("slot_unknown", r.Json["error"]!["code"]!.GetValue<string>());
        r = await Place("Evening");
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal("Evening", r.Json["order"]!["ship_to"]!["delivery_slot"]!.GetValue<string>());
        r = await Place("");
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal("", r.Json["order"]!["ship_to"]!["delivery_slot"]!.GetValue<string>());
    }

    [Fact]
    public void Drop_note_leads_with_the_customers_preferred_time()
    {
        Assert.Equal("Blue gate", BAL.DeliveryFleetBAL.DropNote(new System.Text.Json.Nodes.JsonObject { ["instructions"] = "Blue gate" }));
        Assert.Equal("Customer would like delivery: Evening. Blue gate", BAL.DeliveryFleetBAL.DropNote(new System.Text.Json.Nodes.JsonObject { ["instructions"] = "Blue gate", ["delivery_slot"] = "Evening" }));
        Assert.Equal("Customer would like delivery: Morning.", BAL.DeliveryFleetBAL.DropNote(new System.Text.Json.Nodes.JsonObject { ["delivery_slot"] = "Morning" }));
        Assert.Equal("", BAL.DeliveryFleetBAL.DropNote(new System.Text.Json.Nodes.JsonObject()));
    }

    [Fact]
    public async Task Promo_popup_is_off_until_switched_on_and_keeps_links_on_site()
    {
        var admin = await Admin();
        var anon = Factory.Browser();
        Assert.False((await anon.Get("/api/promo-popup")).Json["enabled"]!.GetValue<bool>());
        var r = await admin.Put("/api/admin/growth/settings", new { promo_popup = new { enabled = true, title = "Diwali sale", body = "Up to 40% off", button_label = "See deals", link = "/search?sort=discount", delay_seconds = 3 } });
        Assert.True(r.Status == 200, r.ToString());
        var got = (await anon.Get("/api/promo-popup")).Json;
        Assert.Equal("Diwali sale", got["title"]!.GetValue<string>()); Assert.Equal("/search?sort=discount", got["link"]!.GetValue<string>()); Assert.Equal(3, got["delay_seconds"]!.GetValue<int>());
        await admin.Put("/api/admin/growth/settings", new { promo_popup = new { link = "https://evil.example/x" } });
        got = (await anon.Get("/api/promo-popup")).Json;
        Assert.Equal("", got["link"]!.GetValue<string>()); Assert.Equal("", got["button_label"]!.GetValue<string>());
        await admin.Put("/api/admin/growth/settings", new { promo_popup = new { link = "//evil.example" } });
        Assert.Equal("", (await anon.Get("/api/promo-popup")).Json["link"]!.GetValue<string>());
        Assert.Equal(400, (await admin.Put("/api/admin/growth/settings", new { promo_popup = new { delay_seconds = 99 } })).Status);
    }

    [Fact]
    public async Task New_badge_marks_fresh_products_only_when_switched_on()
    {
        var admin = await Admin();
        var (_, freshId, _) = await ShirtInStock("9400000616", "newbadge-fresh");
        var (_, oldId, _) = await ShirtInStock("9400000617", "newbadge-old", "33KOVAI7777K1Z");
        await Refresh(freshId); await Refresh(oldId);
        await ApiFactory.DbExecAsync("UPDATE products SET created_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 40 DAY) WHERE id = @oldId", new { oldId });
        var freshSlug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @freshId", new { freshId });
        var oldSlug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @oldId", new { oldId });
        async Task<Dictionary<string, bool>> Flags()
        {
            var items = (await admin.Get("/api/catalog/products?q=shirt")).Json["items"]!.AsArray();
            return items.ToDictionary(i => i!["slug"]!.GetValue<string>(), i => i!["is_new"]!.GetValue<bool>());
        }
        var off = await Flags();
        Assert.All(off.Values, v => Assert.False(v));
        var r = await admin.Put("/api/admin/growth/settings", new { new_badge = new { enabled = true, days = 14 } });
        Assert.True(r.Status == 200, r.ToString());
        var on = await Flags();
        Assert.True(on[freshSlug]); Assert.False(on[oldSlug]);
    }

    [Fact]
    public async Task Newsletter_box_is_off_until_admin_opens_it_and_collects_clean_addresses_once()
    {
        var admin = await Admin();
        Assert.False((await admin.Get("/api/newsletter")).Json["enabled"]!.GetValue<bool>());
        var r = await admin.Post("/api/newsletter", new { email = "a@example.com" });
        Assert.Equal(400, r.Status); Assert.Equal("newsletter_off", r.Json["error"]!["code"]!.GetValue<string>());
        r = await admin.Put("/api/admin/growth/settings", new { newsletter = new { enabled = true, title = "Join us" } });
        Assert.True(r.Status == 200, r.ToString());
        var box = (await admin.Get("/api/newsletter")).Json;
        Assert.True(box["enabled"]!.GetValue<bool>()); Assert.Equal("Join us", box["title"]!.GetValue<string>());
        r = await admin.Post("/api/newsletter", new { email = "not-an-email" });
        Assert.Equal(400, r.Status); Assert.Equal("invalid_email", r.Json["error"]!["code"]!.GetValue<string>());
        Assert.Equal(201, (await admin.Post("/api/newsletter", new { email = "  Meena@Example.com " })).Status);
        Assert.Equal(201, (await admin.Post("/api/newsletter", new { email = "meena@example.com" })).Status);
        var list = (await admin.Get("/api/admin/growth/newsletter")).Json;
        Assert.Equal(1, list["total"]!.GetValue<long>()); Assert.Equal("meena@example.com", list["items"]![0]!["email"]!.GetValue<string>());
        var shopper = await LoginPhone("9620000613", "Not Staff");
        Assert.Equal(403, (await shopper.Get("/api/admin/growth/newsletter")).Status);
        Assert.Equal(200, (await admin.Delete($"/api/admin/growth/newsletter/{list["items"]![0]!["id"]!.GetValue<string>()}")).Status);
        Assert.Equal(0, (await admin.Get("/api/admin/growth/newsletter")).Json["total"]!.GetValue<long>());
    }

    [Fact]
    public async Task Wishlist_share_link_is_private_switchable_and_dies_when_stopped()
    {
        var admin = await Admin();
        var (_, productId, _) = await ShirtInStock("9400000614", "wishshare-shirt");
        await Refresh(productId);
        var me = await LoginPhone("9620000614", "Meena Kumar");
        Assert.Equal(200, (await me.Put($"/api/wishlist/{productId}")).Status);
        var st = (await me.Get("/api/wishlist/share")).Json;
        Assert.False(st["enabled"]!.GetValue<bool>()); Assert.Null(st["token"]);
        var off = await me.Post("/api/wishlist/share");
        Assert.Equal(400, off.Status); Assert.Equal("share_off", off.Json["error"]!["code"]!.GetValue<string>());

        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { wishlist_share = new { enabled = true } })).Status);
        var token = (await me.Post("/api/wishlist/share")).Json["token"]!.GetValue<string>();
        Assert.True(token.Length >= 16);
        Assert.Equal(token, (await me.Post("/api/wishlist/share")).Json["token"]!.GetValue<string>());
        var shared = await Anon($"/api/wishlist/shared/{token}");
        Assert.Equal(200, shared.Status);
        Assert.Equal("Meena", shared.Json["owner"]!.GetValue<string>()); Assert.Single(shared.Json["items"]!.AsArray());
        Assert.Equal(404, (await Anon("/api/wishlist/shared/" + new string('x', 24))).Status);

        var gone = await me.Delete("/api/wishlist/share");
        Assert.Equal(200, gone.Status); Assert.Null(gone.Json["token"]);
        Assert.Equal(404, (await Anon($"/api/wishlist/shared/{token}")).Status);
        var next = (await me.Post("/api/wishlist/share")).Json["token"]!.GetValue<string>();
        Assert.NotEqual(token, next);
        await admin.Put("/api/admin/growth/settings", new { wishlist_share = new { enabled = false } });
        Assert.Equal(404, (await Anon($"/api/wishlist/shared/{next}")).Status);
    }

    [Fact]
    public async Task Coupon_with_a_huge_or_odd_money_value_is_refused_not_a_server_error()
    {
        var admin = await Admin();
        object Body(string code, string kind, long value, long min = 0, long? max = null, long? usage = null) =>
            new { code, description = "", kind, value, min_order_paise = min, max_discount_paise = max, usage_limit = usage, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false };
        foreach (var (code, kind, value, min, max, usage) in new (string, string, long, long, long?, long?)[]
        {
            ("HUGE1", "flat", 1_000_000_000_000, 0, null, null), ("HUGE2", "flat", -5, 0, null, null), ("HUGE3", "flat", 0, 0, null, null),
            ("HUGE4", "percent", 9001, 0, null, null), ("HUGE5", "flat", 500, 1_000_000_000_000_000, null, null),
            ("HUGE6", "flat", 500, 0, 1_000_000_000_000_000, null), ("HUGE7", "flat", 500, -1, null, null), ("HUGE8", "flat", 500, 0, null, 5_000_000_000),
        })
        {
            var r = await admin.Post("/api/admin/coupons", Body(code, kind, value, min, max, usage));
            Assert.True(r.Status is >= 400 and < 500, $"{code} gave {r.Status}");
        }
        Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM coupons WHERE code LIKE 'HUGE%'"));
    }

    [Fact]
    public async Task Wrong_coupon_codes_at_checkout_are_limited_to_thirty_an_hour_and_the_quote_still_works()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000511", "guess-shirt");
        await Refresh(productId);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "REALCODE", description = "", kind = "flat", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
        var buyer = await LoginPhone("9620000511", "Guesser");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Task<Res> Quote(string code) => buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = code });
        Assert.Null((await Quote("REALCODE")).Json["coupon"]!["error"]);   // a right code costs nothing
        for (var i = 0; i < 30; i++) Assert.NotNull((await Quote($"WRONG{i:000}")).Json["coupon"]!["error"]);
        var blocked = await Quote("REALCODE");
        Assert.Equal(200, blocked.Status);                                // the bill still shows, only the typed code is refused
        Assert.Contains("Too many", blocked.Json["coupon"]!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_last_use_of_a_coupon_goes_to_one_order_when_five_customers_order_at_once()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000521", "race-shirt");
        await Refresh(productId);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "ONLYONE", description = "", kind = "flat", value = 1000, min_order_paise = 0, usage_limit = 1, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
        var buyers = new List<(Api Who, string Addr)>();
        for (var i = 0; i < 5; i++)
        {
            var b = await LoginPhone($"96200006{i:00}", $"Racer {i}");
            var addr = await AddAddress(b, state: "33");
            Assert.Equal(200, (await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 })).Status);
            buyers.Add((b, addr));
        }
        var results = await Task.WhenAll(buyers.Select(x => x.Who.Post("/api/orders", new { address_id = x.Addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "ONLYONE" })));
        var codes = results.Select(r => r.Status).ToList();
        Assert.True(codes.Count(c => c == 201) == 1, string.Join(",", codes));
        Assert.All(codes.Where(c => c != 201), c => Assert.True(c is 400 or 409, string.Join(",", codes)));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT used_count FROM coupons WHERE code = 'ONLYONE'"));
    }

    [Fact]
    public async Task Cancelling_one_order_three_times_at_once_gives_back_one_coupon_use_and_one_unit_of_stock()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000531", "cancel-race-shirt");
        await Refresh(productId);
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "CANCELRACE", description = "", kind = "flat", value = 1000, min_order_paise = 0, usage_limit = 5, per_user_limit = 5, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
        var stockBefore = await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @id", new { id = variantId });
        var buyer = await LoginPhone("9620000531", "Cancel Racer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "CANCELRACE" });
        Assert.True(r.Status == 201, r.ToString());
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        Assert.Equal(stockBefore - 1, await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @id", new { id = variantId }));
        var res = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => buyer.Post($"/api/orders/{orderId}/cancel", new { reason = "Ordered by mistake" })));
        var codes = res.Select(x => x.Status).ToList();
        Assert.True(codes.Count(c => c == 200) == 1 && codes.Where(c => c != 200).All(c => c is 400 or 409), string.Join(",", codes));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT used_count FROM coupons WHERE code = 'CANCELRACE'"));
        Assert.Equal(stockBefore, await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @id", new { id = variantId }));
    }

    [Fact]
    public async Task Returning_everything_from_a_two_seller_coupon_order_zeroes_each_sellers_ledger()
    {
        var admin = await Admin();
        var (varA, prodA, sellerA) = await ShirtInStock("9400000541", "cons-shirt-a");
        var (varB, prodB, sellerB) = await ShirtInStock("9400000542", "cons-shirt-b", "29MYSUR1234M1Z");
        await Refresh(prodA); await Refresh(prodB);
        var ownerA = await LoginPhone("9400000541", "Owner A"); var ownerB = await LoginPhone("9400000542", "Owner B");
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "SAVE10", description = "", kind = "percent", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
        var buyer = await LoginPhone("9620000541", "Returner");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 2 });
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "SAVE10" });
        Assert.True(r.Status == 201, r.ToString());
        var order = r.Json["order"]!; var orderId = order["id"]!.GetValue<string>();
        var subs = order["sub_orders"]!.AsArray();
        Assert.Equal(2, subs.Count);
        var subA = (await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @orderId AND seller_id = @sellerA", new { orderId, sellerA })).ToString();
        var subB = (await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @orderId AND seller_id = @sellerB", new { orderId, sellerB })).ToString();
        foreach (var (sid, owner) in new[] { (subA, ownerA), (subB, ownerB) })
        {
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/confirm")).Status);
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/pack")).Status);
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "AWB77" })).Status);
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/deliver")).Status);
        }
        var returnable = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]!;
        long refunds = 0;
        foreach (var (sid, owner) in new[] { (subA, ownerA), (subB, ownerB) })
        {
            var items = returnable[sid]!.AsArray().Select(i => new { order_item_id = i!["order_item_id"]!.GetValue<string>(), qty = i["qty_left"]!.GetValue<int>() }).ToArray();
            Assert.NotEmpty(items);
            var ret = await buyer.Post("/api/returns", new { sub_order_id = sid, items, reason = "size_fit", refund_upi = "priya@okaxis" });
            Assert.True(ret.Status == 201, ret.ToString());
            refunds += ret.Json["refund_amount"]!.GetValue<long>();
            var rid = ret.Json["id"]!.GetValue<string>();
            Assert.Equal(200, (await owner.Post($"/api/seller/returns/{rid}", new { action = "approve" })).Status);
            Assert.Equal(200, (await owner.Post($"/api/seller/returns/{rid}", new { action = "received" })).Status);
        }
        Assert.Equal(order["grand_total"]!.GetValue<long>(), refunds);
        Assert.True(order["discount_total"]!.GetValue<long>() > 0);
        // The seller's own courier took the cash, so the ledger carries that cash as owed back (cod_collected).
        // Every other entry must net to zero once everything is returned.
        foreach (var sellerId in new[] { sellerA, sellerB })
            Assert.Equal(0L, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount), 0) FROM seller_ledger WHERE seller_id = @sellerId AND kind <> 'cod_collected'", new { sellerId }));
    }

    [Fact]
    public async Task Returning_a_two_unit_line_one_at_a_time_refunds_the_discounted_total_once()
    {
        var admin = await Admin();
        var (varA, prodA, sellerA) = await ShirtInStock("9400000551", "cons-shirt-p");
        await Refresh(prodA);
        var ownerA = await LoginPhone("9400000551", "Owner P");
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "SAVE10", description = "", kind = "percent", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
        var buyer = await LoginPhone("9620000551", "Partial Returner");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 2 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "SAVE10" });
        Assert.True(r.Status == 201, r.ToString());
        var order = r.Json["order"]!; var orderId = order["id"]!.GetValue<string>();
        var sid = order["sub_orders"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/confirm")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/pack")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "AWB78" })).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/deliver")).Status);
        long refunds = 0;
        for (var step = 0; step < 2; step++)
        {
            var line = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]![sid]!.AsArray()[0]!;
            Assert.Equal(2 - step, line["qty_left"]!.GetValue<int>());
            var ret = await buyer.Post("/api/returns", new { sub_order_id = sid, items = new[] { new { order_item_id = line["order_item_id"]!.GetValue<string>(), qty = 1 } }, reason = "size_fit", refund_upi = "priya@okaxis" });
            Assert.True(ret.Status == 201, ret.ToString());
            refunds += ret.Json["refund_amount"]!.GetValue<long>();
            var rid = ret.Json["id"]!.GetValue<string>();
            Assert.Equal(200, (await ownerA.Post($"/api/seller/returns/{rid}", new { action = "approve" })).Status);
            Assert.Equal(200, (await ownerA.Post($"/api/seller/returns/{rid}", new { action = "received" })).Status);
        }
        Assert.Equal(order["grand_total"]!.GetValue<long>(), refunds);
        Assert.Equal(0L, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount), 0) FROM seller_ledger WHERE seller_id = @sellerA AND kind <> 'cod_collected'", new { sellerA }));
    }

    [Fact]
    public async Task Paid_order_with_one_part_cancelled_and_the_other_returned_refunds_exactly_what_was_paid()
    {
        var admin = await Admin();
        var (varA, prodA, sellerA) = await ShirtInStock("9400000561", "cons-shirt-m");
        var (varB, prodB, sellerB) = await ShirtInStock("9400000562", "cons-shirt-n", "29MYSUR1234M1Z");
        await Refresh(prodA); await Refresh(prodB);
        var ownerA = await LoginPhone("9400000561", "Owner M");
        Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code = "SAVE10", description = "", kind = "percent", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
        var buyer = await LoginPhone("9620000561", "Mixed Returner");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 2 });
        await buyer.Post("/api/cart/items", new { variant_id = varB, qty = 1 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "SAVE10" });
        Assert.True(r.Status == 201, r.ToString());
        var order = r.Json["order"]!; var orderId = order["id"]!.GetValue<string>(); var total = order["grand_total"]!.GetValue<long>();
        await ApiFactory.DbExecAsync("UPDATE orders SET payment_method = 'online', payment_status = 'paid' WHERE id = @orderId", new { orderId });
        await ApiFactory.DbExecAsync("INSERT INTO payments (id, order_id, provider, provider_order_id, provider_payment_id, amount_paise, currency, status, method, error) VALUES (UUID(), @orderId, 'razorpay', 'order_SYNTH_M', 'pay_SYNTH_MIXED', @total, 'INR', 'captured', '', '')", new { orderId, total });
        var keep = (await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @orderId AND seller_id = @sellerA", new { orderId, sellerA })).ToString();
        var drop = (await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @orderId AND seller_id = @sellerB", new { orderId, sellerB })).ToString();
        var c = await buyer.Post($"/api/orders/{orderId}/cancel", new { sub_order_id = drop, reason = "Ordered by mistake" });
        Assert.True(c.Status == 200, c.ToString());
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{keep}/confirm")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{keep}/pack")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{keep}/ship", new { courier_name = "DTDC", tracking_number = "AWB79" })).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{keep}/deliver")).Status);
        var line = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]![keep]!.AsArray();
        var items = line.Select(i => new { order_item_id = i!["order_item_id"]!.GetValue<string>(), qty = i["qty_left"]!.GetValue<int>() }).ToArray();
        var ret = await buyer.Post("/api/returns", new { sub_order_id = keep, items, reason = "size_fit", refund_upi = "priya@okaxis" });
        Assert.True(ret.Status == 201, ret.ToString());
        var rid = ret.Json["id"]!.GetValue<string>();
        Assert.Equal(200, (await ownerA.Post($"/api/seller/returns/{rid}", new { action = "approve" })).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/returns/{rid}", new { action = "received" })).Status);
        Assert.Equal(total, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount_paise), 0) FROM refunds WHERE order_id = @orderId", new { orderId }));
        Assert.Equal(0L, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount), 0) FROM seller_ledger WHERE seller_id = @sellerA", new { sellerA }));
    }

    [Fact]
    public async Task Returning_an_order_with_a_seller_funded_coupon_refunds_what_was_paid_and_zeroes_the_ledger()
    {
        var (varA, prodA, sellerA) = await ShirtInStock("9400000571", "cons-shirt-s");
        await Refresh(prodA);
        var ownerA = await LoginPhone("9400000571", "Owner S");
        var cp = await ownerA.Post("/api/seller/coupons", new { code = "KOVAI100", kind = "flat", value = 10000, min_order_paise = 50000 });
        Assert.True(cp.Status == 201, cp.ToString());
        var buyer = await LoginPhone("9620000571", "Seller Coupon Returner");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 2 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "KOVAI100" });
        Assert.True(r.Status == 201, r.ToString());
        var order = r.Json["order"]!; var orderId = order["id"]!.GetValue<string>();
        var sid = order["sub_orders"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/confirm")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/pack")).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "AWB80" })).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/orders/{sid}/deliver")).Status);
        var items = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]![sid]!.AsArray().Select(i => new { order_item_id = i!["order_item_id"]!.GetValue<string>(), qty = i["qty_left"]!.GetValue<int>() }).ToArray();
        var ret = await buyer.Post("/api/returns", new { sub_order_id = sid, items, reason = "size_fit", refund_upi = "priya@okaxis" });
        Assert.True(ret.Status == 201, ret.ToString());
        var rid = ret.Json["id"]!.GetValue<string>();
        Assert.Equal(200, (await ownerA.Post($"/api/seller/returns/{rid}", new { action = "approve" })).Status);
        Assert.Equal(200, (await ownerA.Post($"/api/seller/returns/{rid}", new { action = "received" })).Status);
        Assert.Equal(order["grand_total"]!.GetValue<long>(), ret.Json["refund_amount"]!.GetValue<long>());
        Assert.Equal(0L, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount), 0) FROM seller_ledger WHERE seller_id = @sellerA AND kind <> 'cod_collected'", new { sellerA }));
    }

    [Fact]
    public async Task One_unit_in_stock_goes_to_exactly_one_of_six_customers_ordering_at_once()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000581", "oversell-shirt");
        await Refresh(productId);
        await ApiFactory.DbExecAsync("UPDATE variants SET stock = 1 WHERE id = @variantId", new { variantId });
        await ApiFactory.DbExecAsync("UPDATE inventory_levels SET quantity = 1 WHERE variant_id = @variantId", new { variantId });
        var buyers = new List<(Api Who, string Addr)>();
        for (var i = 0; i < 6; i++)
        {
            var b = await LoginPhone($"96200007{i:00}", $"Oversell {i}");
            var addr = await AddAddress(b, state: "33");
            Assert.Equal(200, (await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 })).Status);
            buyers.Add((b, addr));
        }
        var results = await Task.WhenAll(buyers.Select(x => x.Who.Post("/api/orders", new { address_id = x.Addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") })));
        var codes = results.Select(r => r.Status).OrderBy(c => c).ToList();
        Assert.True(codes.Count(c => c == 201) == 1 && codes.Where(c => c != 201).All(c => c is 400 or 409), string.Join(",", codes));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<int>("SELECT quantity FROM inventory_levels WHERE variant_id = @variantId", new { variantId }));
    }

    [Fact]
    public async Task A_seller_suspended_mid_order_cannot_take_new_orders_or_ship_but_the_buyer_can_cancel()
    {
        var admin = await Admin();
        var (varA, prodA, sellerA) = await ShirtInStock("9400000591", "suspend-shirt");
        await Refresh(prodA);
        var ownerA = await LoginPhone("9400000591", "Owner Z");
        var buyer = await LoginPhone("9620000591", "Suspend Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        var order = r.Json["order"]!; var orderId = order["id"]!.GetValue<string>();
        var sid = order["sub_orders"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(200, (await admin.Post($"/api/admin/sellers/{sellerA}/suspend", new { reason = "Fake products reported" })).Status);
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        var r2 = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r2.Status == 400, r2.ToString());
        Assert.Equal("cart_empty", r2.ErrorCode);
        Assert.Equal(403, (await ownerA.Post($"/api/seller/orders/{sid}/confirm")).Status);
        Assert.Equal(200, (await buyer.Post($"/api/orders/{orderId}/cancel", new { reason = "Ordered by mistake" })).Status);
    }

    [Fact]
    public async Task A_price_change_between_the_quote_and_the_order_is_refused_until_the_buyer_sees_the_new_total()
    {
        var (varA, prodA, _) = await ShirtInStock("9400000601", "price-watch-shirt");
        await Refresh(prodA);
        var buyer = await LoginPhone("9620000601", "Price Watcher");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        var shown = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["summary"]!["grand_total"]!.GetValue<long>();
        await ApiFactory.DbExecAsync("UPDATE variants SET price_paise = 120000 WHERE id = @varA", new { varA });
        await Refresh(prodA);
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), expected_total = shown });
        Assert.True(r.Status == 409, r.ToString());
        Assert.Equal("total_changed", r.ErrorCode);
        var again = (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod" })).Json["summary"]!["grand_total"]!.GetValue<long>();
        Assert.Equal(120000, again);
        var ok = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), expected_total = again });
        Assert.True(ok.Status == 201, ok.ToString());
        Assert.Equal(120000, ok.Json["order"]!["grand_total"]!.GetValue<long>());
    }

    [Fact]
    public async Task Checkout_refuses_cod_over_the_limit_cod_switched_off_too_many_units_and_sold_out_items_with_clear_codes()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000611", "refusals-shirt");
        await Refresh(prodA);
        var buyer = await LoginPhone("9620000611", "Refusal Buyer");
        var addr = await AddAddress(buyer, state: "33");
        Task<Res> Order(string method = "cod") => buyer.Post("/api/orders", new { address_id = addr, payment_method = method, idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.Equal(200, (await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 })).Status);
        try
        {
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { cod_max_order_paise = 50000 })).Status);
            var over = await Order();
            Assert.True(over.Status == 400, over.ToString());
            Assert.Equal("cod_limit", over.ErrorCode);
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { cod_max_order_paise = 5000000, cod_enabled = false })).Status);
            var off = await Order();
            Assert.True(off.Status == 400, off.ToString());
            Assert.Equal("cod_unavailable", off.ErrorCode);
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { cod_enabled = true, max_qty_per_item = 1 })).Status);
            await ApiFactory.DbExecAsync("UPDATE cart_items SET qty = 2 WHERE variant_id = @varA", new { varA });
            var many = await Order();
            Assert.True(many.Status == 409, many.ToString());   // the cart line is flagged first, so it is a cart_changed with the limit in the words
            Assert.Equal("cart_changed", many.ErrorCode);
            Assert.Contains("at most 1", many.ToString());
        }
        finally
        {
            await admin.Put("/api/admin/settings", new { cod_max_order_paise = 5000000, cod_enabled = true, max_qty_per_item = 10 });
        }
        await ApiFactory.DbExecAsync("UPDATE variants SET stock = 0 WHERE id = @varA", new { varA });
        var other = await LoginPhone("9620000612", "Late Buyer");
        var gone = await other.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        Assert.True(gone.Status == 400, gone.ToString());
        Assert.Equal("out_of_stock", gone.ErrorCode);
    }

    [Fact]
    public async Task The_checkout_quote_says_why_a_coupon_cannot_be_used()
    {
        var admin = await Admin();
        var (varA, prodA, _) = await ShirtInStock("9400000621", "coupon-why-shirt");
        await Refresh(prodA);
        foreach (var code in new[] { "EXPIRED", "SOON", "GONE", "BIGSPEND", "FIRST", "ONCE" })
            Assert.Equal(201, (await admin.Post("/api/admin/coupons", new { code, description = "", kind = "flat", value = 1000, min_order_paise = 0, usage_limit = 100, per_user_limit = 1, is_active = true, show_on_checkout = false, is_automatic = false })).Status);
        await ApiFactory.DbExecAsync("UPDATE coupons SET ends_at = DATE_SUB(UTC_TIMESTAMP(), INTERVAL 1 DAY) WHERE code = 'EXPIRED'");
        await ApiFactory.DbExecAsync("UPDATE coupons SET starts_at = DATE_ADD(UTC_TIMESTAMP(), INTERVAL 1 DAY) WHERE code = 'SOON'");
        await ApiFactory.DbExecAsync("UPDATE coupons SET usage_limit = 1, used_count = 1 WHERE code = 'GONE'");
        await ApiFactory.DbExecAsync("UPDATE coupons SET min_order_paise = 99999999 WHERE code = 'BIGSPEND'");
        await ApiFactory.DbExecAsync("UPDATE coupons SET first_order_only = 1 WHERE code = 'FIRST'");
        var buyer = await LoginPhone("9620000621", "Coupon Why");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        async Task<string> Why(string code) => (await buyer.Post("/api/checkout/quote", new { address_id = addr, payment_method = "cod", coupon_code = code })).Json["coupon"]!["error"]!.GetValue<string>();
        Assert.Contains("expired", await Why("EXPIRED"));
        Assert.Contains("not active yet", await Why("SOON"));
        Assert.Contains("fully used", await Why("GONE"));
        Assert.Contains("more to use this coupon", await Why("BIGSPEND"));
        // one real order first, then FIRST and ONCE both turn the buyer away
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "ONCE" });
        Assert.True(r.Status == 201, r.ToString());
        await buyer.Post("/api/cart/items", new { variant_id = varA, qty = 1 });
        Assert.Contains("already used", await Why("ONCE"));
        Assert.Contains("first order only", await Why("FIRST"));
    }

    [Fact]
    public async Task Review_gates_give_clear_codes_for_non_buyers_own_products_short_text_switched_off_and_own_review_votes()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000631", "review-gate-shirt");
        await Refresh(productId);
        const string url = "/api/catalog/products/review-gate-shirt/reviews";
        const string text = "Works well, fits true to size and the cotton feels good.";
        var owner = await LoginPhone("9400000631", "Gate Owner");
        var stranger = await LoginPhone("9620000631", "Gate Stranger");
        var buyer = await LoginPhone("9620000632", "Gate Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var o = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(o.Status == 201, o.ToString());
        var sid = o.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'delivered', delivered_at = UTC_TIMESTAMP(6) WHERE id = @sid", new { sid });
        Task<Res> Write(Api who, string body = text) => who.Put(url, new { rating = 5, title = "Good", body });
        var r = await Write(stranger); Assert.True(r.Status == 400, r.ToString()); Assert.Equal("not_purchased", r.ErrorCode);
        r = await Write(owner); Assert.True(r.Status == 400, r.ToString()); Assert.Equal("own_product", r.ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/review-settings", new { min_body_chars = 30 })).Status);
        r = await Write(buyer, "Nice"); Assert.True(r.Status == 400, r.ToString()); Assert.Equal("review_too_short", r.ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/review-settings", new { min_body_chars = 0 })).Status);
        r = await Write(buyer); Assert.True(r.Status is 200 or 201, r.ToString());
        var rid = await ApiFactory.DbScalarAsync<string>("SELECT CAST(id AS CHAR) FROM reviews WHERE sub_order_id = @sid", new { sid });
        foreach (var act in new[] { "helpful", "report" })
        {
            r = await buyer.Post($"/api/reviews/{rid}/{act}", act == "report" ? new { reason = "spam" } : new { });
            Assert.True(r.Status == 400, act + " " + r);
            Assert.Equal("own_review", r.ErrorCode);
        }
        Assert.Equal(200, (await admin.Put("/api/admin/review-settings", new { feature_reviews = false })).Status);
        r = await Write(buyer); Assert.True(r.Status == 400, r.ToString()); Assert.Equal("reviews_off", r.ErrorCode);
        Assert.Equal(200, (await admin.Put("/api/admin/review-settings", new { feature_reviews = true })).Status);
    }

    private static string Token(Res served) => served.Json["items"]![0]!["href"]!.GetValue<string>().Split("t=")[1];

    [Fact]
    public async Task A_sponsored_link_is_charged_once_and_only_for_the_visitor_it_was_shown_to()
    {
        var admin = await Admin();
        var (_, productId, _) = await ShirtInStock("9400000641", "ad-click-shirt");
        await Refresh(productId);
        var seller = await LoginPhone("9400000641", "Ad Owner");
        var create = await seller.Post("/api/seller/ads", new { name = "Shirt push", product_ids = new[] { productId }, placements = new[] { "search", "product", "home" }, bid_paise = 500, daily_budget_paise = 100000 });
        Assert.True(create.Status == 201, create.ToString());
        var campaignId = create.Json["id"]!.GetValue<string>();
        var approve = await admin.Post($"/api/admin/ads/{campaignId}/approve");
        Assert.True(approve.Status == 200 && approve.Json["status"]!.GetValue<string>() == "active", approve.ToString());

        async Task<JsonNode> Mine() => (await seller.Get("/api/seller/ads")).Json["campaigns"]![0]!;
        Task<Res> Click(Browser b, string token, string? visitor) => b.Get($"/api/ads/click?t={token}", null, visitor is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["Cookie"] = $"pc_vid={visitor}" });

        using var a = Factory.Browser();
        using var stranger = Factory.Browser();
        var served = await a.Get("/api/ads/serve?placement=home");
        Assert.Equal(200, served.Status);
        var cookie = Assert.Single(served.SetCookies, c => c.StartsWith("pc_vid="));
        Assert.Contains("httponly", cookie.ToLowerInvariant()); Assert.Contains("path=/api", cookie.ToLowerInvariant());
        var visitor = a.Cookies["pc_vid"];
        var token = Token(served);

        Assert.Equal(302, (await Click(a, token, visitor)).Status);          // the visitor it was shown to: charged
        for (var i = 0; i < 5; i++) Assert.Equal(302, (await Click(a, token, visitor)).Status);   // replayed: free
        Assert.Equal(302, (await Click(stranger, token, null)).Status);    // never shown to this browser: free
        var mine = await Mine();
        Assert.Equal(500, mine["spend_paise"]!.GetValue<long>());
        Assert.Equal(1, mine["stats"]!["clicks"]!.GetValue<int>());
        Assert.Equal(6, mine["stats"]!["invalid_clicks"]!.GetValue<int>());

        var forged = await Click(a, token[..^3] + "xyz", visitor);          // not one of our links: opens the home page, free
        Assert.Equal(302, forged.Status);
        mine = await Mine();
        Assert.Equal(500, mine["spend_paise"]!.GetValue<long>());
    }

    [Fact]
    public async Task A_package_the_sellers_courier_brought_back_is_cancelled_with_stock_back_and_a_prepaid_refund()
    {
        var (variantId, productId, sellerId) = await ShirtInStock("9400000651", "rto-shirt");
        await Refresh(productId);
        var owner = await LoginPhone("9400000651", "RTO Owner");
        async Task<int> Stock() => await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @variantId", new { variantId });
        async Task<(string Id, JsonNode Order)> Place(string phone, string name, int qty)
        {
            var b = await LoginPhone(phone, name);
            var addr = await AddAddress(b, state: "33");
            await b.Post("/api/cart/items", new { variant_id = variantId, qty });
            var r = await b.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(r.Status == 201, r.ToString());
            return (r.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>(), r.Json["order"]!);
        }
        async Task Ship(string sid)
        {
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/confirm")).Status);
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/pack")).Status);
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "AWB55555" })).Status);
        }
        var (sub1, _) = await Place("9620000651", "Away From Home", 2);
        var early = await owner.Post($"/api/seller/orders/{sub1}/rto", new { });
        Assert.Equal("not_shipped", early.ErrorCode);
        await Ship(sub1);
        Assert.Equal(8, await Stock());
        var r1 = await owner.Post($"/api/seller/orders/{sub1}/rto", new { note = "Customer refused the package" });
        Assert.True(r1.Status == 200, r1.ToString());
        Assert.Equal("cancelled", r1.Json["status"]!.GetValue<string>());
        Assert.Equal(10, await Stock());
        Assert.StartsWith("Returned to the seller by the courier (RTO): Customer refused", await ApiFactory.DbScalarAsync<string>("SELECT cancel_reason FROM sub_orders WHERE id = @sub1", new { sub1 }));
        Assert.Equal("seller", await ApiFactory.DbScalarAsync<string>("SELECT cancelled_by FROM sub_orders WHERE id = @sub1", new { sub1 }));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM seller_ledger WHERE sub_order_id = @sub1", new { sub1 }));   // no sale is ever posted

        // prepaid: the customer is refunded in full; a package with our delivery partners comes back through them instead
        var (sub2, order2) = await Place("9620000652", "Prepaid Away", 1);
        var orderId = order2["id"]!.GetValue<string>(); var total = order2["grand_total"]!.GetValue<long>();
        await ApiFactory.DbExecAsync("UPDATE orders SET payment_method = 'online', payment_status = 'paid' WHERE id = @orderId", new { orderId });
        await ApiFactory.DbExecAsync("INSERT INTO payments (id, order_id, provider, provider_order_id, provider_payment_id, amount_paise, currency, status, method, error) VALUES (UUID(), @orderId, 'razorpay', 'order_SYNTH_R', 'pay_SYNTH_RTO', @total, 'INR', 'captured', '', '')", new { orderId, total });
        await Ship(sub2);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET shipping_provider = 'fleet' WHERE id = @sub2", new { sub2 });
        Assert.Equal("not_own_courier", (await owner.Post($"/api/seller/orders/{sub2}/rto", new { })).ErrorCode);
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET shipping_provider = 'manual' WHERE id = @sub2", new { sub2 });
        Assert.Equal("cancelled", (await owner.Post($"/api/seller/orders/{sub2}/rto", new { })).Json["status"]!.GetValue<string>());
        Assert.Equal(total, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount_paise), 0) FROM refunds WHERE sub_order_id = @sub2", new { sub2 }));
    }

    [Fact]
    public async Task A_guest_cart_merges_into_the_account_cart_skipping_unknown_items_and_refusing_too_many_of_one_item()
    {
        var (varA, prodA, _) = await ShirtInStock("9400000661", "merge-shirt-a");
        var (varB, prodB, _) = await ShirtInStock("9400000662", "merge-shirt-b", "29MYSUR1234M1Z");
        await Refresh(prodA); await Refresh(prodB);
        var buyer = await LoginPhone("9620000661", "Guest Merger");
        var r = await buyer.Post("/api/cart/merge", new { items = new object[] { new { variant_id = varA, qty = 2 }, new { variant_id = Guid.NewGuid(), qty = 1 }, new { variant_id = varB, qty = 10 } } });
        Assert.True(r.Status == 200, r.ToString());
        var qtys = r.Json["groups"]!.AsArray().SelectMany(g => g!["lines"]!.AsArray()).Select(l => l!["qty"]!.GetValue<int>()).OrderBy(q => q).ToList();
        Assert.Equal(2, qtys.Count);                 // the unknown item was skipped
        Assert.Equal(2, qtys[0]);
        Assert.Equal(10, qtys[1]);
        Assert.Equal(422, (await buyer.Post("/api/cart/merge", new { items = new object[] { new { variant_id = varB, qty = 99 } } })).Status);   // more than 10 of one item is refused up front
        var again = await buyer.Post("/api/cart/merge", new { items = new object[] { new { variant_id = varA, qty = 2 } } });
        Assert.Equal(200, again.Status);
        Assert.Equal(2, again.Json["groups"]!.AsArray().SelectMany(g => g!["lines"]!.AsArray()).Count());   // merging again adds no new lines
    }

    [Fact]
    public async Task Seller_deals_wait_for_approval_run_at_the_deal_price_and_the_price_comes_back_on_cancel()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await ShirtInStock("9400000671", "deal-shirt");
        await Refresh(productId);
        var owner = await LoginPhone("9400000671", "Deal Owner");
        const string page = "/api/catalog/products/deal-shirt";
        async Task<long> Price() => (await Factory.Browser().Get(page)).Json["variants"]![0]!["price"]!.GetValue<long>();
        var basePrice = await Price();
        var now = DateTime.UtcNow;
        object Deal() => new { variant_id = variantId, kind = "limited", deal_price_paise = basePrice * 85 / 100, starts_at = now.AddMinutes(-1).ToString("o"), ends_at = now.AddDays(3).ToString("o") };
        var created = await owner.Post("/api/seller/deals", Deal());
        Assert.True(created.Status is 200 or 201, created.ToString());
        var rid = created.Json["id"]!.GetValue<string>();
        Assert.Equal(basePrice, await Price());   // waiting for approval: the price does not move
        Assert.Equal("reason_required", (await admin.Post($"/api/admin/deals/{rid}/reject", new { reason = "" })).ErrorCode);
        Assert.Equal("rejected", (await admin.Post($"/api/admin/deals/{rid}/reject", new { reason = "Price looks inflated" })).Json["status"]!.GetValue<string>());
        Assert.Equal("Price looks inflated", (await owner.Get("/api/seller/deals?status=rejected")).Json["items"]![0]!["note"]!.GetValue<string>());
        Assert.Equal(1, (await admin.Get("/api/admin/deals?status=all")).Json["total"]!.GetValue<int>());
        Assert.Equal(0, (await admin.Get("/api/admin/deals")).Json["total"]!.GetValue<int>());
        try
        {
            // without approval a deal starts at once; cancelling restores the price
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { deals_need_approval = false })).Status);
            var d = await owner.Post("/api/seller/deals", Deal());
            Assert.True(d.Status is 200 or 201, d.ToString());
            Assert.Equal("active", d.Json["status"]!.GetValue<string>());
            Assert.Equal(basePrice * 85 / 100, await Price());
            Assert.Equal(200, (await owner.Post($"/api/seller/deals/{d.Json["id"]!.GetValue<string>()}/cancel")).Status);
            Assert.Equal(basePrice, await Price());
            // staff can stop a running deal; switching deals off blocks new ones
            var d2 = await owner.Post("/api/seller/deals", Deal());
            Assert.Equal("cancelled", (await admin.Post($"/api/admin/deals/{d2.Json["id"]!.GetValue<string>()}/cancel", new { reason = "Brand complaint about pricing" })).Json["status"]!.GetValue<string>());
            Assert.Equal(basePrice, await Price());
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { feature_deals = false })).Status);
            Assert.Equal("deals_off", (await owner.Post("/api/seller/deals", Deal())).ErrorCode);
            Assert.Equal(400, (await admin.Put("/api/admin/settings", new { deal_min_discount_pct = 0 })).Status);
        }
        finally { await admin.Put("/api/admin/settings", new { deals_need_approval = true, feature_deals = true }); }
    }

    [Fact]
    public async Task Buy_again_lists_only_delivered_products_that_are_still_on_sale_and_needs_a_sign_in()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000681", "again-shirt");
        await Refresh(productId);
        var b = await LoginPhone("9620000681", "Repeat Buyer");
        Assert.Equal(401, (await Factory.Browser().Get("/api/orders/buy-again")).Status);
        var addr = await AddAddress(b, state: "33");
        await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var r = await b.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        var orderId = r.Json["order"]!["id"]!.GetValue<string>();
        Assert.Empty((await b.Get("/api/orders/buy-again")).Json["items"]!.AsArray());   // not delivered yet
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET status = 'delivered' WHERE order_id = @orderId", new { orderId });
        var got = await b.Get("/api/orders/buy-again");
        Assert.Equal("again-shirt", got.Json["items"]![0]!["slug"]!.GetValue<string>());
        var other = await LoginPhone("9620000682", "Other Buyer");
        Assert.Empty((await other.Get("/api/orders/buy-again")).Json["items"]!.AsArray());
        await ApiFactory.DbExecAsync("UPDATE products SET status = 'draft' WHERE id = @productId", new { productId });
        Assert.Empty((await b.Get("/api/orders/buy-again")).Json["items"]!.AsArray());   // no longer on sale
        Assert.Equal(422, (await b.Get("/api/orders/buy-again?limit=99")).Status);
    }

    [Fact]
    public async Task Seller_ad_campaigns_are_validated_reviewed_paused_reported_and_private_to_their_seller()
    {
        var admin = await Admin();
        var (_, productId, _) = await ShirtInStock("9400000691", "ad-ctl-shirt");
        var (_, otherProductId, _) = await ShirtInStock("9400000692", "ad-ctl-other", "33RIVAL1234K1Z");
        await Refresh(productId); await Refresh(otherProductId);
        var seller = await LoginPhone("9400000691", "Ad Control Owner");
        var rival = await LoginPhone("9400000692", "Ad Rival");
        object Camp(long bid = 5000, long budget = 10000, Guid[]? products = null, string[]? kw = null) =>
            new { name = "Shirt push", product_ids = products ?? new[] { productId }, placements = new[] { "search", "product", "home" }, bid_paise = bid, daily_budget_paise = budget, keywords = kw ?? Array.Empty<string>() };
        Assert.Equal("bid_too_low", (await seller.Post("/api/seller/ads", Camp(bid: 100))).ErrorCode);
        Assert.Equal("budget_too_low", (await seller.Post("/api/seller/ads", Camp(budget: 5000))).ErrorCode);
        Assert.Equal("invalid_products", (await seller.Post("/api/seller/ads", Camp(products: new[] { otherProductId }))).ErrorCode);
        Assert.Equal(422, (await seller.Post("/api/seller/ads", Camp(budget: 4000))).Status);
        var made = await seller.Post("/api/seller/ads", Camp(kw: new[] { "Kurta ", "kurta" }));
        Assert.True(made.Status == 201, made.ToString());
        Assert.Equal("pending", made.Json["status"]!.GetValue<string>());
        Assert.Equal("kurta", Assert.Single(made.Json["keywords"]!.AsArray())!.GetValue<string>());
        var id = made.Json["id"]!.GetValue<string>();
        using (var anon = Factory.Browser())
            Assert.Empty((await anon.Get("/api/ads/serve?placement=search&q=kurta")).Json["items"]!.AsArray());   // not approved: never shown
        Assert.Equal("active", (await admin.Post($"/api/admin/ads/{id}/approve")).Json["status"]!.GetValue<string>());
        Assert.Equal("paused", (await seller.Post($"/api/seller/ads/{id}/pause")).Json["status"]!.GetValue<string>());
        Assert.Equal("active", (await seller.Post($"/api/seller/ads/{id}/resume")).Json["status"]!.GetValue<string>());
        Assert.Equal(422, (await seller.Post($"/api/seller/ads/{id}/explode")).Status);
        Assert.Equal(404, (await rival.Get($"/api/seller/ads/{id}/report")).Status);
        Assert.Equal(404, (await rival.Post($"/api/seller/ads/{id}/pause")).Status);
        var rep = await seller.Get($"/api/seller/ads/{id}/report");
        Assert.Equal(200, rep.Status);
        Assert.Empty(rep.Json["products"]!.AsArray());   // nothing served yet
        Assert.Equal(422, (await seller.Get($"/api/seller/ads/{id}/report?days=500")).Status);
        Assert.Equal("reason_required", (await admin.Post($"/api/admin/ads/{id}/reject", new { reason = "no" })).ErrorCode);
        Assert.Equal("rejected", (await admin.Post($"/api/admin/ads/{id}/reject", new { reason = "Misleading product" })).Json["status"]!.GetValue<string>());
        Assert.Equal(1, (await admin.Get("/api/admin/ads?status=all")).Json["total"]!.GetValue<int>());
        Assert.Equal(0, (await admin.Get("/api/admin/ads?status=active")).Json["total"]!.GetValue<int>());
        try
        {
            Assert.Equal(200, (await admin.Put("/api/admin/settings", new { feature_ads = false })).Status);
            Assert.Equal("ads_off", (await seller.Post("/api/seller/ads", Camp())).ErrorCode);
        }
        finally { await admin.Put("/api/admin/settings", new { feature_ads = true }); }
    }

    [Fact]
    public async Task A_cart_holds_50_different_items_and_a_wishlist_200()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000701", "cap-shirt");
        var (_, otherProductId, _) = await ShirtInStock("9400000702", "cap-other", "33CAPPY1234K1Z");
        await Refresh(productId); await Refresh(otherProductId);
        var b = await LoginPhone("9620000701", "Hoarder");
        var userId = b.User["id"]!.GetValue<string>();
        // the rows are filler: they only need to be counted, so the foreign keys are skipped while they are written
        const string fill = "SET FOREIGN_KEY_CHECKS = 0; INSERT INTO {0} {1} WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {2}) SELECT {3} FROM n; SET FOREIGN_KEY_CHECKS = 1;";
        await ApiFactory.DbExecAsync(string.Format(fill, "cart_items", "(user_id, variant_id, qty, id)", 50, "@userId, UUID(), 1, UUID()"), new { userId });
        var full = await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        Assert.Equal("cart_full", full.ErrorCode);
        // a line already in the cart can still change when the cart is full: drop one filler and add the real one, then raise it
        await ApiFactory.DbExecAsync("DELETE FROM cart_items WHERE user_id = @userId LIMIT 1", new { userId });
        Assert.Equal(200, (await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 })).Status);
        Assert.Equal(200, (await b.Post("/api/cart/items", new { variant_id = variantId, qty = 2 })).Status);

        Assert.Equal(200, (await b.Put($"/api/wishlist/{productId}")).Status);
        await ApiFactory.DbExecAsync(string.Format(fill, "wishlist_items", "(user_id, product_id, created_at)", 199, "@userId, UUID(), UTC_TIMESTAMP(6)"), new { userId });
        Assert.Equal(200, (await b.Put($"/api/wishlist/{productId}")).Status);   // already on the list: no change
        Assert.Equal("wishlist_full", (await b.Put($"/api/wishlist/{otherProductId}")).ErrorCode);
    }

    private async Task<(Api Rider, string PartnerId)> ReadyPartnerAsync(Api admin, string phone, string name, string zoneId, double lat, double lng)
    {
        using var bitmap = new SkiaSharp.SKBitmap(400, 400); bitmap.Erase(SkiaSharp.SKColors.Red); using var image = SkiaSharp.SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");
        var rider = await LoginPhone(phone, name);
        var reg = await rider.Post("/api/delivery/register", new { name, city = "Chennai", address = "12 Gandhi Road", vehicle_type = "bike", vehicle_no = "tn 38 ab 1234", license_no = "TN38 20190012345", id_proof_type = "aadhaar", id_proof_no = "234567890123", zone_id = zoneId });
        Assert.True(reg.Status == 201, reg.ToString());
        foreach (var (kind, bytes, file, type) in new[] { ("photo", encoded.ToArray(), "me.png", "image/png"), ("license", pdf, "dl.pdf", "application/pdf"), ("id_proof", pdf, "id.pdf", "application/pdf") })
        {
            var form = new MultipartFormDataContent(); var part = new ByteArrayContent(bytes); part.Headers.ContentType = new(type); form.Add(part, "file", file);
            Assert.Equal(200, (await rider.B.SendAsync(HttpMethod.Post, $"/api/delivery/me/docs/{kind}", form, rider.Token)).Status);
        }
        Assert.Equal(200, (await rider.Put("/api/delivery/me/bank", new { holder = name, account_number = "123456789012", confirm_account_number = "123456789012", ifsc = "SBIN0001234" })).Status);
        Assert.Equal("submitted", (await rider.Post("/api/delivery/me/submit")).Json["kyc_status"]!.GetValue<string>());
        var pid = (await rider.Get("/api/delivery/me")).Json["id"]!.GetValue<string>();
        Assert.Equal(200, (await admin.Post($"/api/admin/delivery/partners/{pid}/kyc", new { action = "approve", zone_id = zoneId })).Status);
        Assert.Equal(200, (await rider.Post("/api/delivery/me/online", new { online = true })).Status);
        Assert.True((await rider.Post("/api/delivery/me/location", new { lat, lng })).Json["ok"]!.GetValue<bool>());
        return (rider, pid);
    }

    [Fact]
    public async Task Another_partner_cannot_reach_a_trip_offered_to_a_partner()
    {
        var admin = await Admin();
        var zoneId = Guid.NewGuid().ToString();
        await ApiFactory.DbExecAsync("INSERT INTO delivery_zones (id, name, city, pincodes, is_active) VALUES (@zoneId, 'Chennai Central', 'Chennai', '[\"600001\",\"600028\",\"600040\"]', 1)", new { zoneId });
        Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { auto_assign = false, fleet_mode = "zones" })).Status);
        var (variantId, productId, sellerId) = await ShirtInStock("9400000731", "idor-fleet-shirt");
        await ApiFactory.DbExecAsync("UPDATE warehouses SET city = 'Chennai', pincode = '600001' WHERE seller_id = @sellerId", new { sellerId });
        await Refresh(productId);
        var owner = await LoginPhone("9400000731", "Fleet Owner");
        var (a, aId) = await ReadyPartnerAsync(admin, "9600000731", "Rider A", zoneId, 13.0830, 80.2710);
        var (b, _) = await ReadyPartnerAsync(admin, "9600000732", "Rider B", zoneId, 13.0830, 80.2710);
        var buyer = await LoginPhone("9600000733", "Fleet Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var placed = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(placed.Status == 201, placed.ToString());
        var subId = placed.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await owner.Post($"/api/seller/orders/{subId}/confirm");
        await owner.Post($"/api/seller/orders/{subId}/ready-for-pickup");
        var assigned = await admin.Post("/api/admin/delivery/assign", new { sub_order_id = subId, partner_id = aId });
        Assert.Equal(200, assigned.Status);
        var tripId = assigned.Json["id"]!.GetValue<string>();
        var checks = new Dictionary<string, Res>
        {
            ["trip"] = await b.Get($"/api/delivery/trips/{tripId}"),
            ["accept"] = await b.Post($"/api/delivery/offers/{tripId}/accept"),
            ["reject"] = await b.Post($"/api/delivery/offers/{tripId}/reject", new { reason = "busy" }),
            ["status"] = await b.Post($"/api/delivery/trips/{tripId}/status", new { to = "picked", code = "1234" }),
            ["deliver"] = await b.Post($"/api/delivery/trips/{tripId}/deliver", new { code = "1234" }),
            ["fail"] = await b.Post($"/api/delivery/trips/{tripId}/fail", new { reason = "not_available" }),
            ["proof"] = await b.Get($"/api/delivery/trips/{tripId}/proof"),
        };
        var bad = checks.Where(kv => kv.Value.Status is not (403 or 404)).Select(kv => $"{kv.Key}={kv.Value.Status}").ToList();
        Assert.True(bad.Count == 0, string.Join(", ", bad));
        Assert.Equal(200, (await a.Get($"/api/delivery/trips/{tripId}")).Status);
        Assert.Equal("offered", await ApiFactory.DbScalarAsync<string>("SELECT status FROM delivery_assignments WHERE id = @tripId", new { tripId }));
    }

    [Fact]
    public async Task Staff_offer_a_package_to_a_partner_who_can_decline_then_accept_and_pick_it_up_with_the_sellers_code()
    {
        var admin = await Admin();
        var zoneId = Guid.NewGuid().ToString();
        await ApiFactory.DbExecAsync("INSERT INTO delivery_zones (id, name, city, pincodes, is_active) VALUES (@zoneId, 'Chennai Central', 'Chennai', '[\"600001\",\"600028\",\"600040\"]', 1)", new { zoneId });
        Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { auto_assign = false, fleet_mode = "zones" })).Status);
        var (variantId, productId, sellerId) = await ShirtInStock("9400000711", "fleet-shirt");
        await ApiFactory.DbExecAsync("UPDATE warehouses SET city = 'Chennai', pincode = '600001' WHERE seller_id = @sellerId", new { sellerId });   // the store is inside the fleet zone
        await Refresh(productId);
        var owner = await LoginPhone("9400000711", "Fleet Owner");
        var (rider, pid) = await ReadyPartnerAsync(admin, "9600000701", "Kumar Rider", zoneId, 13.0830, 80.2710);
        var buyer = await LoginPhone("9600000702", "Fleet Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var placed = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(placed.Status == 201, placed.ToString());
        var subId = placed.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        var orderId = placed.Json["order"]!["id"]!.GetValue<string>();

        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{subId}/confirm")).Status);
        var view = (await owner.Get($"/api/seller/orders/{subId}")).Json;
        Assert.True(view["fleet"]!["eligible"]!.GetValue<bool>());
        Assert.False(view["fleet"]!["choice"]!.GetValue<bool>());
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{subId}/pack")).Status);
        Assert.Equal("fleet_order", (await owner.Post($"/api/seller/orders/{subId}/ship", new { courier_name = "DTDC", tracking_number = "AWB99999" })).ErrorCode);
        var ready = await owner.Post($"/api/seller/orders/{subId}/ready-for-pickup");
        Assert.True(ready.Status == 200, ready.ToString());
        var code = ready.Json["fleet"]!["pickup_code"]!.GetValue<string>();
        Assert.Equal(4, code.Length);
        Assert.Equal("waiting", ready.Json["fleet"]!["step"]!["status"]!.GetValue<string>());

        var queue = (await admin.Get("/api/admin/delivery/queue")).Json;
        Assert.Equal(1, queue["counts"]!["waiting"]!.GetValue<int>());
        var cands = (await admin.Get($"/api/admin/delivery/packages/{subId}/candidates")).Json;
        Assert.True(cands[0]!["ok"]!.GetValue<bool>());
        Assert.Equal(200, (await admin.Post("/api/admin/delivery/assign", new { sub_order_id = subId, partner_id = pid })).Status);
        var offer = (await rider.Get("/api/delivery/feed")).Json["offers"]![0]!;
        Assert.InRange(offer["seconds_left"]!.GetValue<int>(), 1, 30);
        Assert.Equal("", offer["drop"]!["name"]!.GetValue<string>());     // the customer's details stay hidden until accepted
        Assert.True((await rider.Post($"/api/delivery/offers/{offer["id"]!.GetValue<string>()}/reject", new { reason = "vehicle", note = "Puncture" })).Json["ok"]!.GetValue<bool>());
        Assert.Equal(1, (await admin.Get("/api/admin/delivery/queue")).Json["counts"]!["waiting"]!.GetValue<int>());

        var again = await admin.Post("/api/admin/delivery/assign", new { sub_order_id = subId, partner_id = pid });
        var tripId = again.Json["id"]!.GetValue<string>();
        var accepted = await rider.Post($"/api/delivery/offers/{tripId}/accept");
        Assert.Equal("accepted", accepted.Json["status"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(accepted.Json["drop"]!["name"]!.GetValue<string>()));
        Assert.Equal("Kumar Rider", (await owner.Get($"/api/seller/orders/{subId}")).Json["fleet"]!["partner"]!["name"]!.GetValue<string>());

        var trip = $"/api/delivery/trips/{tripId}";
        Assert.Equal("invalid_step", (await rider.Post($"{trip}/status", new { to = "on_the_way" })).ErrorCode);
        Assert.Equal(200, (await rider.Post($"{trip}/status", new { to = "at_store", lat = 13.0827, lng = 80.2707 })).Status);
        Assert.Equal("wrong_code", (await rider.Post($"{trip}/status", new { to = "picked", code = code == "0000" ? "1111" : "0000" })).ErrorCode);
        Assert.Equal("picked", (await rider.Post($"{trip}/status", new { to = "picked", code, lat = 13.0827, lng = 80.2707 })).Json["status"]!.GetValue<string>());
        var seen = (await buyer.Get($"/api/orders/{orderId}")).Json;
        Assert.Equal("shipped", seen["sub_orders"]![0]!["status"]!.GetValue<string>());
        Assert.Equal("Kumar Rider", seen["fleet"]![subId]!["partner"]!["name"]!.GetValue<string>());
        Assert.Equal(4, seen["fleet"]![subId]!["otp"]!.GetValue<string>().Length);
    }

    [Fact]
    public async Task Auto_assign_asks_the_nearest_partner_first_then_the_next_and_a_failed_attempt_goes_back_to_the_seller()
    {
        var admin = await Admin();
        var zoneId = Guid.NewGuid().ToString();
        await ApiFactory.DbExecAsync("INSERT INTO delivery_zones (id, name, city, pincodes, is_active) VALUES (@zoneId, 'Chennai North', 'Chennai', '[\"600001\",\"600028\",\"600040\"]', 1)", new { zoneId });
        Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { auto_assign = true, offer_seconds = 10, max_offers = 3, stuck_minutes = 30 })).Status);
        var (variantId, productId, sellerId) = await ShirtInStock("9400000721", "auto-shirt");
        await ApiFactory.DbExecAsync("UPDATE warehouses SET city = 'Chennai', pincode = '600001', lat = 13.0827, lng = 80.2707 WHERE seller_id = @sellerId", new { sellerId });
        await Refresh(productId);
        var owner = await LoginPhone("9400000721", "Auto Owner");
        var (near, nearId) = await ReadyPartnerAsync(admin, "9600000801", "Near Rider", zoneId, 13.0830, 80.2700);
        var (far, farId) = await ReadyPartnerAsync(admin, "9600000802", "Far Rider", zoneId, 13.1200, 80.2900);
        var buyer = await LoginPhone("9600000803", "Auto Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var placed = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(placed.Status == 201, placed.ToString());
        var orderId = placed.Json["order"]!["id"]!.GetValue<string>();
        var subId = placed.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        await owner.Post($"/api/seller/orders/{subId}/confirm");
        var ready = await owner.Post($"/api/seller/orders/{subId}/ready-for-pickup");   // straight from confirmed: packs it too
        Assert.True(ready.Status == 200, ready.ToString());
        Assert.Equal("packed", ready.Json["status"]!.GetValue<string>());
        Assert.Equal("offered", ready.Json["fleet"]!["step"]!["status"]!.GetValue<string>());
        var first = (await near.Get("/api/delivery/feed")).Json["offers"]!.AsArray();
        Assert.Single(first);
        Assert.Empty((await far.Get("/api/delivery/feed")).Json["offers"]!.AsArray());

        // nobody answers in time: the request moves to the next partner
        var firstId = first[0]!["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE delivery_assignments SET expires_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 1 SECOND) WHERE id = @firstId", new { firstId });
        Assert.Equal("offer_expired", (await near.Post($"/api/delivery/offers/{firstId}/accept")).ErrorCode);
        var second = (await far.Get("/api/delivery/feed")).Json["offers"]!.AsArray();
        Assert.Single(second);
        // the second declines and nobody else is free: the package waits in the staff queue with both tries on it
        await far.Post($"/api/delivery/offers/{second[0]!["id"]!.GetValue<string>()}/reject", new { reason = "too_far" });
        var queue = (await admin.Get("/api/admin/delivery/queue")).Json;
        Assert.Equal(1, queue["counts"]!["waiting"]!.GetValue<int>());
        Assert.Equal(new[] { "expired", "rejected" }, queue["items"]![0]!["tries"]!.AsArray().Select(t => t!["status"]!.GetValue<string>()).ToArray());

        // staff assign directly (the partner agreed on the phone); picked up, then the customer is not available
        var direct = await admin.Post("/api/admin/delivery/assign", new { sub_order_id = subId, partner_id = nearId, direct = true });
        Assert.Equal("accepted", direct.Json["status"]!.GetValue<string>());
        var tripId = direct.Json["id"]!.GetValue<string>();
        var code = (await owner.Get($"/api/seller/orders/{subId}")).Json["fleet"]!["pickup_code"]!.GetValue<string>();
        var trip = $"/api/delivery/trips/{tripId}";
        Assert.Equal("picked", (await near.Post($"{trip}/status", new { to = "picked", code })).Json["status"]!.GetValue<string>());
        var failed = await near.Post($"{trip}/fail", new { reason = "not_available", note = "Phone switched off" });
        Assert.Equal("failed", failed.Json["status"]!.GetValue<string>());
        Assert.Contains("Customer not available", failed.Json["fail_reason"]!.GetValue<string>());
        Assert.Equal(1, (await admin.Get("/api/admin/delivery/queue?tab=failed")).Json["counts"]!["failed"]!.GetValue<int>());
        var back = await admin.Post($"/api/admin/delivery/assignments/{tripId}/resolve", new { action = "return" });
        Assert.Equal("return", back.Json["kind"]!.GetValue<string>());
        Assert.Equal("picked", back.Json["status"]!.GetValue<string>());
        var backId = back.Json["id"]!.GetValue<string>();
        Assert.Equal("wrong_code", (await near.Post($"/api/delivery/trips/{backId}/returned", new { code = code == "0000" ? "1111" : "0000" })).ErrorCode);
        Assert.Equal("delivered", (await near.Post($"/api/delivery/trips/{backId}/returned", new { code })).Json["status"]!.GetValue<string>());
        Assert.Equal("cancelled", (await buyer.Get($"/api/orders/{orderId}")).Json["sub_orders"]![0]!["status"]!.GetValue<string>());   // back with the seller
        Assert.Equal(10, await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }));   // stock is back
    }

    [Fact]
    public async Task Staff_can_close_a_trip_when_the_partners_phone_died_and_switching_a_partner_off_keeps_packages_in_hand()
    {
        var admin = await Admin();
        var zoneId = Guid.NewGuid().ToString();
        await ApiFactory.DbExecAsync("INSERT INTO delivery_zones (id, name, city, pincodes, is_active) VALUES (@zoneId, 'Chennai South', 'Chennai', '[\"600001\",\"600028\",\"600040\"]', 1)", new { zoneId });
        Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { auto_assign = false, fleet_mode = "zones" })).Status);
        var (variantId, productId, sellerId) = await ShirtInStock("9400000731", "off-shirt");
        await ApiFactory.DbExecAsync("UPDATE warehouses SET city = 'Chennai', pincode = '600001' WHERE seller_id = @sellerId", new { sellerId });
        await Refresh(productId);
        var owner = await LoginPhone("9400000731", "Off Owner");
        var (rider, pid) = await ReadyPartnerAsync(admin, "9600000961", "Off Rider", zoneId, 13.083, 80.271);
        async Task<string> ReadyOrder(string phone)
        {
            var b = await LoginPhone(phone, "Buyer " + phone[^3..]);
            var addr = await AddAddress(b, state: "33");
            await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            var r = await b.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(r.Status == 201, r.ToString());
            var sid = r.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
            await owner.Post($"/api/seller/orders/{sid}/confirm");
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/ready-for-pickup")).Status);
            return sid;
        }
        async Task<string> Code(string sid) => (await owner.Get($"/api/seller/orders/{sid}")).Json["fleet"]!["pickup_code"]!.GetValue<string>();

        // the partner's phone died after handing over: staff confirm it from the order page
        var s1 = await ReadyOrder("9600000962");
        var t1 = (await admin.Post("/api/admin/delivery/assign", new { sub_order_id = s1, partner_id = pid, direct = true })).Json["id"]!.GetValue<string>();
        Assert.Equal(200, (await rider.Post($"/api/delivery/trips/{t1}/status", new { to = "picked", code = await Code(s1) })).Status);
        var closed = await admin.Post($"/api/admin/sub-orders/{s1}/deliver");
        Assert.True(closed.Status == 200, closed.ToString());
        Assert.Equal("delivered", closed.Json["sub_orders"]![0]!["status"]!.GetValue<string>());
        var done = (await admin.Get($"/api/admin/delivery/trips/{t1}")).Json;
        Assert.Equal("delivered", done["status"]!.GetValue<string>());
        Assert.Equal(3000, done["fee"]!.GetValue<long>());
        Assert.True(done["cod_amount"]!.GetValue<long>() > 0);
        Assert.Equal(done["cod_amount"]!.GetValue<long>(), done["cod_collected"]!.GetValue<long>());
        Assert.Contains(done["log"]!.AsArray(), x => x!["note"]!.GetValue<string>().StartsWith("Marked delivered by staff"));
        var feed = (await rider.Get("/api/delivery/feed")).Json;
        Assert.Empty(feed["active"]!.AsArray());
        Assert.Equal(done["cod_amount"]!.GetValue<long>(), feed["cash_in_hand"]!.GetValue<long>());
        Assert.Equal(1, feed["today"]!["trips"]!.GetValue<int>());

        // one package picked up, another only offered; then staff switch the partner off
        var s2 = await ReadyOrder("9600000963"); var s3 = await ReadyOrder("9600000964");
        var picked = (await admin.Post("/api/admin/delivery/assign", new { sub_order_id = s2, partner_id = pid, direct = true })).Json["id"]!.GetValue<string>();
        Assert.Equal(200, (await rider.Post($"/api/delivery/trips/{picked}/status", new { to = "picked", code = await Code(s2) })).Status);
        var offered = (await admin.Post("/api/admin/delivery/assign", new { sub_order_id = s3, partner_id = pid })).Json;
        Assert.Equal("offered", offered["status"]!.GetValue<string>());
        var off = await admin.Post($"/api/admin/delivery/partners/{pid}/active", new { active = false, reason = "Documents expired" });
        Assert.True(off.Status == 200, off.ToString());
        Assert.Equal(1, off.Json["trips_in_hand"]!.GetValue<int>());
        Assert.False(off.Json["is_online"]!.GetValue<bool>());
        var waiting = (await admin.Get("/api/admin/delivery/queue")).Json["items"]!.AsArray().Select(i => i!["sub_order_id"]!.GetValue<string>()).ToList();
        Assert.Contains(s3, waiting); Assert.DoesNotContain(s2, waiting);
        feed = (await rider.Get("/api/delivery/feed")).Json;
        Assert.Empty(feed["offers"]!.AsArray());
        Assert.False(feed["taking_requests"]!.GetValue<bool>());
        Assert.Equal(picked, Assert.Single(feed["active"]!.AsArray())!["id"]!.GetValue<string>());
        Assert.Equal(403, (await rider.Post("/api/delivery/me/online", new { online = true })).Status);
        Assert.Contains((await rider.Post($"/api/delivery/offers/{offered["id"]!.GetValue<string>()}/accept")).Status, new[] { 403, 409 });
        // the package in hand can still be delivered or brought back, and its location is still shared
        Assert.Equal(200, (await rider.Post("/api/delivery/me/location", new { lat = 13.07, lng = 80.26 })).Status);
        Assert.Equal(200, (await rider.Post($"/api/delivery/trips/{picked}/status", new { to = "on_the_way" })).Status);
        var failed = await rider.Post($"/api/delivery/trips/{picked}/fail", new { reason = "not_available" });
        Assert.Equal("failed", failed.Json["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_bad_weather_fee_is_collected_with_the_package_and_the_partner_earns_the_bonus()
    {
        var admin = await Admin();
        var zoneId = Guid.NewGuid().ToString();
        await ApiFactory.DbExecAsync("INSERT INTO delivery_zones (id, name, city, pincodes, is_active) VALUES (@zoneId, 'Chennai West', 'Chennai', '[\"600001\",\"600028\",\"600040\"]', 1)", new { zoneId });
        Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { auto_assign = false, fleet_mode = "zones", weather_bonus_paise = 2000 })).Status);
        var (variantId, productId, sellerId) = await ShirtInStock("9400000741", "rain-shirt");
        await ApiFactory.DbExecAsync("UPDATE warehouses SET city = 'Chennai', pincode = '600001' WHERE seller_id = @sellerId", new { sellerId });
        await Refresh(productId);
        var owner = await LoginPhone("9400000741", "Rain Owner");
        var (rider, pid) = await ReadyPartnerAsync(admin, "9600000981", "Rain Rider", zoneId, 13.083, 80.271);
        try
        {
            var on = await admin.Put("/api/admin/checkout", new { fees = new { surge_enabled = true, surge_paise = 2500, surge_hours = 2 } });
            Assert.True(on.Status == 200, on.ToString());
            Assert.True(on.Json["status"]!["surge_active"]!.GetValue<bool>());
            var b = await LoginPhone("9600000982", "Rain Buyer");
            var addr = await AddAddress(b, state: "33");
            await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            var placed = await b.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(placed.Status == 201, placed.ToString());
            var order = placed.Json["order"]!;
            Assert.Equal("surge", Assert.Single(order["fees"]!.AsArray())!["code"]!.GetValue<string>());
            Assert.Equal(2500, order["fees_total"]!.GetValue<long>());
            var sid = order["sub_orders"]![0]!["id"]!.GetValue<string>();
            await owner.Post($"/api/seller/orders/{sid}/confirm");
            Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/ready-for-pickup")).Status);
            var tripId = (await admin.Post("/api/admin/delivery/assign", new { sub_order_id = sid, partner_id = pid, direct = true })).Json["id"]!.GetValue<string>();
            var feed = (await rider.Get("/api/delivery/feed")).Json;
            Assert.Equal(2000, feed["bonus_now"]!.GetValue<long>());
            var active = feed["active"]![0]!;
            Assert.Equal(2000, active["bonus_now"]!.GetValue<long>());
            Assert.Equal(5000, active["fee_estimate"]!.GetValue<long>());     // 3000 per trip + 2000 bonus
            Assert.Equal(order["grand_total"]!.GetValue<long>(), active["cod_amount"]!.GetValue<long>());   // the fee is collected with the package
            var code = (await owner.Get($"/api/seller/orders/{sid}")).Json["fleet"]!["pickup_code"]!.GetValue<string>();
            Assert.Equal(200, (await rider.Post($"/api/delivery/trips/{tripId}/status", new { to = "picked", code })).Status);
            Assert.Equal(200, (await admin.Post($"/api/admin/sub-orders/{sid}/deliver")).Status);
            var done = (await admin.Get($"/api/admin/delivery/trips/{tripId}")).Json;
            Assert.Equal(3000, done["fee"]!.GetValue<long>());
            Assert.Equal(2000, done["bonus"]!.GetValue<long>());
            var e = (await rider.Get("/api/delivery/earnings")).Json;
            Assert.Equal(2000, e["today"]!["bonuses"]!.GetValue<long>());
            Assert.Equal(5000, e["today"]!["earned"]!.GetValue<long>());
            Assert.Equal(5000, e["unpaid"]!.GetValue<long>());

            // switched off: no bonus on new trips; switching on again without a duration keeps it on until switched off
            var off = await admin.Put("/api/admin/checkout", new { fees = new { surge_enabled = false } });
            Assert.False(off.Json["status"]!["surge_active"]!.GetValue<bool>());
            Assert.Equal(0, (await rider.Get("/api/delivery/feed")).Json["bonus_now"]!.GetValue<long>());
            var again = await admin.Put("/api/admin/checkout", new { fees = new { surge_enabled = true } });
            Assert.True(again.Json["status"]!["surge_active"]!.GetValue<bool>());
            Assert.Null(again.Json["status"]!["surge_until"]);
        }
        finally { await admin.Put("/api/admin/checkout", new { fees = new { surge_enabled = false } }); }
    }

    [Fact]
    public async Task Our_partner_collects_an_approved_return_from_the_customer_and_hands_it_to_the_store()
    {
        var admin = await Admin();
        var zoneId = Guid.NewGuid().ToString();
        await ApiFactory.DbExecAsync("INSERT INTO delivery_zones (id, name, city, pincodes, is_active) VALUES (@zoneId, 'Chennai East', 'Chennai', '[\"600001\",\"600028\",\"600040\"]', 1)", new { zoneId });
        Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { auto_assign = true, fleet_mode = "zones", return_pickups = true })).Status);
        var (variantId, productId, sellerId) = await ShirtInStock("9400000751", "pickup-shirt");
        await ApiFactory.DbExecAsync("UPDATE warehouses SET city = 'Chennai', pincode = '600001' WHERE seller_id = @sellerId", new { sellerId });
        await Refresh(productId);
        var owner = await LoginPhone("9400000751", "Pickup Owner");
        var (rider, partnerId) = await ReadyPartnerAsync(admin, "9600000991", "Return Rider", zoneId, 13.083, 80.271);
        var buyer = await LoginPhone("9600000992", "Return Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var placed = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(placed.Status == 201, placed.ToString());
        var orderId = placed.Json["order"]!["id"]!.GetValue<string>();
        var sid = placed.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();

        // delivered by our partner first
        await owner.Post($"/api/seller/orders/{sid}/confirm");
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{sid}/ready-for-pickup")).Status);
        var offer = (await rider.Get("/api/delivery/feed")).Json["offers"]![0]!;
        var tripId = offer["id"]!.GetValue<string>();
        Assert.Equal(200, (await rider.Post($"/api/delivery/offers/{tripId}/accept")).Status);
        var sellerCode = (await owner.Get($"/api/seller/orders/{sid}")).Json["fleet"]!["pickup_code"]!.GetValue<string>();
        var trip = $"/api/delivery/trips/{tripId}";
        Assert.Equal(200, (await rider.Post($"{trip}/status", new { to = "picked", code = sellerCode })).Status);
        var otp = (await buyer.Get($"/api/orders/{orderId}")).Json["fleet"]![sid]!["otp"]!.GetValue<string>();
        using (var bitmap = new SkiaSharp.SKBitmap(400, 400))
        {
            bitmap.Erase(SkiaSharp.SKColors.Red); using var image = SkiaSharp.SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            var form = new MultipartFormDataContent { { new StringContent(otp), "otp" }, { new StringContent(offer["cod_amount"]!.GetValue<long>().ToString()), "cod_collected" }, { new StringContent("cash"), "cod_method" } };
            var part = new ByteArrayContent(encoded.ToArray()); part.Headers.ContentType = new("image/png"); form.Add(part, "photo", "door.png");
            var done = await rider.B.SendAsync(HttpMethod.Post, $"{trip}/deliver", form, rider.Token);
            Assert.True(done.Status == 200, done.ToString());
        }

        // the customer returns it; the seller approves; our partner is asked to collect it
        var itemId = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]![sid]![0]!["order_item_id"]!.GetValue<string>();
        var ret = await buyer.Post("/api/returns", new { sub_order_id = sid, items = new[] { new { order_item_id = itemId, qty = 1 } }, reason = "size_fit", refund_upi = "priya@okaxis" });
        Assert.True(ret.Status == 201, ret.ToString());
        var rid = ret.Json["id"]!.GetValue<string>();
        var approved = (await owner.Post($"/api/seller/returns/{rid}", new { action = "approve" })).Json;
        Assert.Equal("approved", approved["status"]!.GetValue<string>());
        Assert.True(approved["fleet_pickup"]!["requested"]!.GetValue<bool>());
        Assert.Null(approved["fleet_pickup"]!["code"]);     // the seller does not see the customer's code
        var mine = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["returns"]![0]!;
        var pickupCode = mine["fleet_pickup"]!["code"]!.GetValue<string>();
        Assert.Equal(4, pickupCode.Length);
        var feed = (await rider.Get("/api/delivery/feed")).Json;
        Assert.Equal("pickup", feed["offers"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal(mine["number"]!.GetValue<string>(), feed["offers"]![0]!["return_number"]!.GetValue<string>());
        Assert.Equal(0, feed["offers"]![0]!["cod_amount"]!.GetValue<long>());

        // the partner declines: the return waits in the Return pickups tab and staff assign it
        Assert.True((await rider.Post($"/api/delivery/offers/{feed["offers"]![0]!["id"]!.GetValue<string>()}/reject", new { reason = "busy" })).Json["ok"]!.GetValue<bool>());
        var q = (await admin.Get("/api/admin/delivery/queue?tab=returns")).Json;
        Assert.Equal(1, q["counts"]!["returns"]!.GetValue<int>());
        Assert.Equal("rejected", q["items"]![0]!["tries"]![0]!["status"]!.GetValue<string>());
        var cands = (await admin.Get($"/api/admin/delivery/returns/{rid}/candidates")).Json;
        Assert.Equal(partnerId, cands[0]!["id"]!.GetValue<string>());
        Assert.Contains("already asked", cands[0]!["reasons"]!.ToJsonString());
        var pick = await admin.Post($"/api/admin/delivery/returns/{rid}/assign", new { partner_id = partnerId, direct = true });
        Assert.True(pick.Status == 200, pick.ToString());
        Assert.Equal("pickup", pick.Json["kind"]!.GetValue<string>());
        Assert.Equal("accepted", pick.Json["status"]!.GetValue<string>());
        var ptrip = $"/api/delivery/trips/{pick.Json["id"]!.GetValue<string>()}";

        // at the customer's door: collect with the customer's code
        var view = (await rider.Get(ptrip)).Json;
        Assert.Equal(1, view["items"]![0]!["qty"]!.GetValue<int>());
        Assert.Equal(mine["number"]!.GetValue<string>(), view["return_number"]!.GetValue<string>());
        Assert.Equal("invalid_step", (await rider.Post($"{ptrip}/status", new { to = "at_store" })).ErrorCode);
        Assert.Equal(200, (await rider.Post($"{ptrip}/status", new { to = "reached" })).Status);
        Assert.Equal("wrong_code", (await rider.Post($"{ptrip}/status", new { to = "picked", code = pickupCode == "0000" ? "1111" : "0000" })).ErrorCode);
        Assert.Equal(200, (await rider.Post($"{ptrip}/status", new { to = "picked", code = pickupCode })).Status);
        var sellerView = (await owner.Get("/api/seller/returns")).Json["items"]![0]!;
        Assert.Equal("picked_up", sellerView["status"]!.GetValue<string>());
        Assert.Equal("Our delivery partner", sellerView["pickup_courier"]!.GetValue<string>());
        Assert.Equal(sellerCode, sellerView["fleet_pickup"]!["code"]!.GetValue<string>());

        // handed to the store with the seller's code; the seller receives it (refund, credit note, stock back)
        Assert.Equal(200, (await rider.Post($"{ptrip}/status", new { to = "on_the_way" })).Status);
        var handed = await rider.Post($"{ptrip}/returned", new { code = sellerCode });
        Assert.True(handed.Status == 200, handed.ToString());
        Assert.Equal("delivered", handed.Json["status"]!.GetValue<string>());
        Assert.Equal(3000, handed.Json["fee"]!.GetValue<long>());
        var received = (await owner.Post($"/api/seller/returns/{rid}", new { action = "received" })).Json;
        Assert.Equal("received", received["status"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(received["credit_note_number"]?.GetValue<string>()));
        Assert.Equal(2, (await rider.Get("/api/delivery/earnings")).Json["today"]!["trips"]!.GetValue<int>());   // delivery and pickup both paid
    }

    [Fact]
    public async Task Charged_ad_clicks_are_capped_per_address_whatever_the_browser_and_the_address_groups_are_right()
    {
        // what the limits count: an IPv4 address and its /24, or an IPv6 /64 (one home or phone) and its /48
        Assert.Equal(("49.36.12.7", "49.36.12.0"), BAL.AdsBAL.AddressAndNetwork("49.36.12.7"));
        Assert.Equal(("2401:4900:1c2a:4d5e::", "2401:4900:1c2a::"), BAL.AdsBAL.AddressAndNetwork("2401:4900:1c2a:4d5e::3"));
        Assert.Equal(BAL.AdsBAL.AddressAndNetwork("2401:4900:1c2a:4d5e::1"), BAL.AdsBAL.AddressAndNetwork("2401:4900:1c2a:4d5e::ffff"));
        Assert.Equal(("49.36.12.7", "49.36.12.0"), BAL.AdsBAL.AddressAndNetwork("::ffff:49.36.12.7"));
        Assert.Equal(("not-an-ip", "not-an-ip"), BAL.AdsBAL.AddressAndNetwork("not-an-ip"));

        var admin = await Admin();
        var (_, productId, _) = await ShirtInStock("9400000761", "cap-ad-shirt");
        await Refresh(productId);
        var seller = await LoginPhone("9400000761", "Cap Ad Owner");
        var create = await seller.Post("/api/seller/ads", new { name = "Cap push", product_ids = new[] { productId }, placements = new[] { "home" }, bid_paise = 500, daily_budget_paise = 100000 });
        var cid = create.Json["id"]!.GetValue<string>();
        Assert.Equal("active", (await admin.Post($"/api/admin/ads/{cid}/approve")).Json["status"]!.GetValue<string>());
        Assert.Equal(400, (await admin.Put("/api/admin/settings", new { ads_paid_clicks_per_address = 0 })).Status);
        Assert.Equal(200, (await admin.Put("/api/admin/settings", new { ads_paid_clicks_per_address = 2, ads_paid_clicks_per_network = 3 })).Status);
        try
        {
            for (var i = 0; i < 4; i++)   // one address: a new visitor and browser each time; two clicks are charged
            {
                using var b = Factory.Browser();
                b.UserAgent = $"Phone {i}";
                var served = await b.Get("/api/ads/serve?placement=home");
                Assert.Equal(302, (await b.Get($"/api/ads/click?t={Token(served)}", null, new Dictionary<string, string> { ["Cookie"] = $"pc_vid={b.Cookies["pc_vid"]}" })).Status);
            }
            var mine = (await seller.Get("/api/seller/ads")).Json["campaigns"]![0]!;
            Assert.Equal(2, mine["stats"]!["clicks"]!.GetValue<int>());
            Assert.Equal(2, mine["stats"]!["invalid_clicks"]!.GetValue<int>());
            Assert.Equal(1000, mine["spend_paise"]!.GetValue<long>());
        }
        finally { await admin.Put("/api/admin/settings", new { ads_paid_clicks_per_address = 3, ads_paid_clicks_per_network = 10 }); }
    }

    [Fact]
    public async Task An_order_the_seller_never_confirms_is_cancelled_by_the_system_with_stock_back_but_a_confirmed_one_is_left()
    {
        var (variantId, productId, _) = await ShirtInStock("9400000771", "stale-shirt");
        await Refresh(productId);
        var owner = await LoginPhone("9400000771", "Stale Owner");
        async Task<(Api Buyer, string Sub, string OrderId)> Place(string phone)
        {
            var b = await LoginPhone(phone, "Buyer " + phone[^3..]);
            var addr = await AddAddress(b, state: "33");
            await b.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
            var r = await b.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
            Assert.True(r.Status == 201, r.ToString());
            return (b, r.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>(), r.Json["order"]!["id"]!.GetValue<string>());
        }
        async Task<int> Run()
        {
            using var scope = Factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IOrdersBAL>().CancelUnconfirmedAsync();
        }
        var (waitBuyer, waiting, waitingOrder) = await Place("9620000771");
        var (_, confirmed, _) = await Place("9620000772");
        var (_, fresh, _) = await Place("9620000773");
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{confirmed}/confirm")).Status);
        Assert.Equal(7, await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }));
        Assert.Equal(0, await Run());   // nothing is old enough yet
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET created_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 80 HOUR) WHERE id IN (@waiting, @confirmed)", new { waiting, confirmed });
        Assert.Equal(1, await Run());   // only the unconfirmed old one
        var detail = (await waitBuyer.Get($"/api/orders/{waitingOrder}")).Json["sub_orders"]![0]!;
        Assert.Equal("cancelled", detail["status"]!.GetValue<string>());
        Assert.Equal("system", detail["cancelled_by"]!.GetValue<string>());
        Assert.Equal("confirmed", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @confirmed", new { confirmed }));
        Assert.Equal("placed", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @fresh", new { fresh }));
        Assert.Equal(8, await ApiFactory.DbScalarAsync<int>("SELECT stock FROM variants WHERE id = @variantId", new { variantId }));   // its unit is back
        Assert.Equal(0, await Run());   // nothing is cancelled twice
    }

    [Fact]
    public async Task Maintenance_mode_is_public_validated_and_holds_shopper_orders_but_not_staff_test_orders()
    {
        var admin = await Admin();
        var def = "We are making a few improvements and will be back shortly. Thank you for your patience.";
        var site = (await Anon("/api/site")).Json["maintenance"]!;
        Assert.False(site["on"]!.GetValue<bool>()); Assert.Equal(def, site["message"]!.GetValue<string>());
        foreach (var body in new object[] { new { maintenance_mode = "yes" }, new { maintenance_mode = 1 }, new { maintenance_message = "short" },
                     new { maintenance_message = new string('x', 301) }, new { maintenance_message = 42 }, new { maintenance_message = (string?)null } })
        {
            var bad = await admin.Put("/api/admin/settings", body);
            Assert.True(bad.Status == 400 && bad.ErrorCode == "invalid_setting", body + " " + bad);
        }
        Assert.False((await Anon("/api/site")).Json["maintenance"]!["on"]!.GetValue<bool>());

        var (variantId, productId, _) = await ShirtInStock("9400000781", "closed-shirt");
        await Refresh(productId);
        var buyer = await LoginPhone("9620000781", "Closed Buyer");
        var addr = await AddAddress(buyer, state: "33");
        var adminAddr = await AddAddress(admin, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var on = await admin.Put("/api/admin/settings", new { maintenance_mode = true, maintenance_message = "  Back at  6 pm   after a stock update. " });
        Assert.True(on.Status == 200, on.ToString());
        Assert.Equal("Back at 6 pm after a stock update.", on.Json["maintenance_message"]!.GetValue<string>());
        var live = (await Anon("/api/site")).Json["maintenance"]!;
        Assert.True(live["on"]!.GetValue<bool>()); Assert.Equal("Back at 6 pm after a stock update.", live["message"]!.GetValue<string>());

        var order = new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") };
        var refused = await buyer.Post("/api/orders", order);
        Assert.True(refused.Status == 503 && refused.ErrorCode == "maintenance", refused.ToString());
        Assert.Equal(1, (await buyer.Get("/api/cart")).Json["summary"]!["item_count"]!.GetValue<int>());   // cart kept

        await admin.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });
        var test = await admin.Post("/api/orders", new { address_id = adminAddr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(test.Status == 201, test.ToString());   // staff test order while shoppers wait

        Assert.Equal(200, (await admin.Put("/api/admin/settings", new { maintenance_mode = false })).Status);
        var ok = await buyer.Post("/api/orders", order);
        Assert.True(ok.Status == 201, ok.ToString());
    }

    [Fact]
    public async Task Error_pages_are_editable_and_validated()
    {
        var admin = await Admin();
        var pages = (await Anon("/api/site")).Json["error_pages"]!;
        Assert.True(pages["not_found_search"]!.GetValue<bool>()); Assert.True(pages["not_found_suggestions"]!.GetValue<bool>());
        Assert.Equal("We couldn't find that page", pages["not_found_title"]!.GetValue<string>());
        Assert.Equal("Something went wrong on our side", pages["error_title"]!.GetValue<string>());
        var r = await admin.Put("/api/admin/settings", new { not_found_title = "Lost?", not_found_suggestions = false, error_message = "Our team has been told. Please try again in a minute." });
        Assert.True(r.Status == 200, r.ToString());
        pages = (await Anon("/api/site")).Json["error_pages"]!;
        Assert.Equal("Lost?", pages["not_found_title"]!.GetValue<string>()); Assert.False(pages["not_found_suggestions"]!.GetValue<bool>());
        Assert.Equal("Our team has been told. Please try again in a minute.", pages["error_message"]!.GetValue<string>());
        foreach (var body in new object[] { new { not_found_title = "ab" }, new { error_title = new string('x', 81) }, new { not_found_search = "no" }, new { error_message = "" } })
            Assert.Equal(400, (await admin.Put("/api/admin/settings", body)).Status);
    }

    [Fact]
    public async Task An_approved_delivery_partner_never_gets_a_server_error_from_odd_bodies_or_queries()
    {
        var admin = await Admin();
        var zoneId = Guid.NewGuid().ToString();
        await ApiFactory.DbExecAsync("INSERT INTO delivery_zones (id, name, city, pincodes, is_active) VALUES (@zoneId, 'Chennai Fuzz', 'Chennai', '[\"600001\"]', 1)", new { zoneId });
        var (rider, _) = await ReadyPartnerAsync(admin, "9600000791", "Fuzz Rider", zoneId, 13.0830, 80.2710);
        var routes = Factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Path: "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'))))
            .Where(r => r.Path.StartsWith("/api/delivery/", StringComparison.OrdinalIgnoreCase) && !r.Path.Contains("/admin", StringComparison.OrdinalIgnoreCase) && !r.Path.Contains("/docs/", StringComparison.OrdinalIgnoreCase) && !r.Path.Contains("register", StringComparison.OrdinalIgnoreCase))
            .Distinct().ToList();
        var bodies = new object[] { new { }, new { name = new string('x', 100_000), lat = 1e308, lng = "z", code = "\u0000", online = "maybe", reason = new string('r', 50_000) }, new object[] { }, new { id = (string?)null, lat = -1e308, lng = double.NaN.ToString(), amount_paise = -100_000_000_000_000_000L } };
        var odd = new[] { "-1", "0", "99999999999999999999", new string('x', 3000), "%00", "abc", "' OR 1=1 --" };
        int sent = 0; var bad = new List<string>();
        foreach (var (method, path) in routes)
        {
            var url = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", "00000000-0000-0000-0000-000000000000");
            if (method == "GET")
                foreach (var v in odd)
                {
                    var qs = string.Join("&", new[] { "limit", "page", "status", "days", "from", "to", "lat", "lng" }.Select(n => $"{n}={v}"));
                    var r = await rider.B.Get($"{url}?{qs}", rider.Token); sent++;
                    if (r.Status >= 500) bad.Add($"GET {path} {r.Status}");
                }
            else if (method is "POST" or "PUT" or "PATCH")
                foreach (var body in bodies)
                {
                    var r = await rider.B.SendAsync(new HttpMethod(method), url, body, rider.Token); sent++;
                    if (r.Status >= 500) bad.Add($"{method} {path} {r.Status} {System.Text.Json.JsonSerializer.Serialize(body)[..Math.Min(90, System.Text.Json.JsonSerializer.Serialize(body).Length)]} {r.Text[..Math.Min(150, r.Text.Length)]}");
                }
        }
        Assert.True(sent > 50, $"only {sent} requests");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Distinct().Take(30)));
    }

    [Fact]
    public async Task Parallel_return_requests_and_parallel_seller_actions_refund_and_book_the_ledger_once()
    {
        var (variantId, productId, sellerId) = await ShirtInStock("9400000801", "return-race-shirt");
        await Refresh(productId);
        var owner = await LoginPhone("9400000801", "Return Race Owner");
        var buyer = await LoginPhone("9620000801", "Return Racer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 2 });
        var r = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(r.Status == 201, r.ToString());
        var orderId = r.Json["order"]!["id"]!.GetValue<string>(); var subId = r.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{subId}/confirm")).Status);
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{subId}/pack")).Status);
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{subId}/ship", new { courier_name = "DTDC", tracking_number = "AWB88" })).Status);
        Assert.Equal(200, (await owner.Post($"/api/seller/orders/{subId}/deliver")).Status);
        var line = (await buyer.Get($"/api/orders/{orderId}/returnable")).Json["items"]![subId]![0]!;
        var items = new[] { new { order_item_id = line["order_item_id"]!.GetValue<string>(), qty = 2 } };

        var asks = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => buyer.Post("/api/returns", new { sub_order_id = subId, items, reason = "size_fit", refund_upi = "priya@okaxis" })));
        Assert.Equal(1, asks.Count(x => x.Status == 201));
        Assert.All(asks.Where(x => x.Status != 201), x => Assert.True(x.Status is >= 400 and < 500, x.ToString()));
        var rid = asks.Single(x => x.Status == 201).Json["id"]!.GetValue<string>();
        Assert.Equal(1, await ApiFactory.DbScalarAsync<int>("SELECT COUNT(*) FROM return_requests WHERE sub_order_id = @subId", new { subId }));

        var approves = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => owner.Post($"/api/seller/returns/{rid}", new { action = "approve" })));
        Assert.Equal(1, approves.Count(x => x.Status == 200));
        var receives = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => owner.Post($"/api/seller/returns/{rid}", new { action = "received" })));
        Assert.Equal(1, receives.Count(x => x.Status == 200));
        Assert.Equal(0L, await ApiFactory.DbScalarAsync<long>("SELECT COALESCE(SUM(amount), 0) FROM seller_ledger WHERE seller_id = @sellerId AND kind <> 'cod_collected'", new { sellerId }));
    }

    private Task<Res> Anon(string url) => Factory.Browser().Get(url);
}
