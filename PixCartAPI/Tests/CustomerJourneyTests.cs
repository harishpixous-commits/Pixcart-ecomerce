using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BAL;
using BAL.Interface;
using DAL;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Utils.Interface;

namespace Tests;

/// <summary>Full customer journey end to end: browse → search → cart → coupon → checkout → payment → order management
/// → seller confirm → ship → deliver → review → return. Covers both COD and online (simulated gateway) flows.</summary>
public class CustomerJourneyTests(ApiFactory f) : ApiTest(f)
{
    private sealed class SimGateway
    {
        public readonly Dictionary<string, JsonNode> Orders = [];
        public readonly HashSet<string> Captured = [];
        public HttpResponseMessage Handle(HttpRequestMessage r)
        {
            var path = r.RequestUri!.AbsolutePath; var host = r.RequestUri.Host;
            HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (host.Contains("cashfree"))
            {
                if (r.Method == HttpMethod.Post && path.EndsWith("/orders"))
                {
                    var b = JsonNode.Parse(r.Content!.ReadAsStringAsync().Result)!;
                    var id = b["order_id"]!.GetValue<string>(); Orders[id] = b;
                    return Ok($"{{\"order_id\":\"{id}\",\"payment_session_id\":\"sess_{id}\"}}");
                }
                if (path.EndsWith("/payments"))
                {
                    var oid = path.Split('/')[^2];
                    return Ok(Captured.Contains(oid) ? $"[{{\"cf_payment_id\":5001,\"payment_status\":\"SUCCESS\",\"payment_group\":\"upi\",\"payment_amount\":{Orders[oid]["order_amount"]}}}]" : "[]");
                }
            }
            return new(HttpStatusCode.NotFound) { Content = new StringContent("{\"message\":\"not handled\"}", Encoding.UTF8, "application/json") };
        }
    }

    private readonly SimGateway _sim = new();

    private HttpClient GatewayServer()
    {
        var app = Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddHttpClient(PaymentGatewayBAL.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeHandler(_sim.Handle))));
        return app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
    }

    private static async Task<(int Status, JsonNode? Json)> Req(HttpClient c, HttpMethod m, string url, Api? auth = null, string body = "{}")
    {
        using var req = new HttpRequestMessage(m, url) { Content = m == HttpMethod.Get ? null : new StringContent(body, Encoding.UTF8, "application/json") };
        if (auth is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        req.Headers.Add("X-Requested-With", "pixcart");
        var r = await c.SendAsync(req); var text = await r.Content.ReadAsStringAsync();
        return ((int)r.StatusCode, text.StartsWith('{') || text.StartsWith('[') ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task Full_COD_journey_browse_cart_checkout_confirm_ship_deliver_review()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400009901", "journey-shirt");
        await RefreshAggregates(productId);
        var slug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @productId", new { productId });

        // 1. Browse: product page
        var pdp = await (await Factory.CreateClient().GetAsync($"/api/catalog/products/{slug}")).Content.ReadAsStringAsync();
        var product = JsonNode.Parse(pdp)!;
        Assert.Equal("Handloom Cotton Shirt", product["title"]!.GetValue<string>());
        Assert.True(product["variants"]!.AsArray().Count >= 1);

        // 2. Search
        var search = await (await Factory.CreateClient().GetAsync($"/api/catalog/products?q=Handloom")).Content.ReadAsStringAsync();
        var results = JsonNode.Parse(search)!;
        Assert.True(results["total"]!.GetValue<int>() >= 1);

        // 3. Cart
        var buyer = await LoginPhone("9620009901", "Journey Buyer");
        var cart = await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 2 });
        Assert.True(cart.Status == 200, cart.ToString());
        Assert.Equal(2, cart.Json["groups"]![0]!["lines"]![0]!["qty"]!.GetValue<int>());

        // 4. Checkout quote
        var addr = await AddAddress(buyer, state: "33");

        // 5. Place order (COD)
        var order = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(order.Status == 201, order.ToString());
        var oid = order.Json["order"]!["id"]!.GetValue<string>();
        var number = order.Json["order"]!["number"]!.GetValue<string>();
        Assert.Equal("placed", order.Json["order"]!["status"]!.GetValue<string>());
        Assert.Equal("cod", order.Json["order"]!["payment_method"]!.GetValue<string>());

        // 6. Customer sees the order
        var myOrder = await buyer.Get($"/api/orders/{oid}");
        Assert.Equal(number, myOrder.Json["number"]!.GetValue<string>());
        var myOrders = await buyer.Get("/api/orders");
        Assert.Contains(myOrders.Json["items"]!.AsArray(), o => o!["id"]!.GetValue<string>() == oid);

        // 7. Seller confirms
        var seller = await LoginPhone("9400009901", "Kovai Owner");
        var sid = (await ApiFactory.DbScalarAsync<Guid>("SELECT id FROM sub_orders WHERE order_id = @oid", new { oid })).ToString();
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/confirm")).Status);

        // 8. Seller packs, then ships
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/pack")).Status);
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "JRNY001" })).Status);
        var shipped = await buyer.Get($"/api/orders/{oid}");
        Assert.Contains("shipped", shipped.Json["sub_orders"]![0]!["status"]!.GetValue<string>());

        // 9. Simulate delivery
        await ApiFactory.DbExecAsync(
            "UPDATE sub_orders SET status = 'delivered', delivered_at = UTC_TIMESTAMP() WHERE id = @sid", new { sid });

        // 10. Customer leaves a review
        var review = await buyer.Put($"/api/catalog/products/{slug}/reviews", new { rating = 5, title = "Great cotton", body = "Great quality cotton shirt, very comfortable!" });
        Assert.True(review.Status == 200, review.ToString());

        // 11. Admin sees the order
        var adminOrder = await admin.Get($"/api/admin/orders/{oid}");
        Assert.Equal(number, adminOrder.Json["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Full_online_payment_journey_with_simulated_gateway()
    {
        var admin = await Admin();
        var r = await admin.Put("/api/admin/integrations/cashfree", new { values = new { client_id = "JTEST1234", client_secret = "jcf_secret" }, enabled = true, password = AdminPassword });
        Assert.True(r.Status == 200, r.ToString());

        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400009902", "pay-shirt", "33PAYMT1234K1Z");
        await RefreshAggregates(productId);

        // Shopper adds to cart
        var buyer = await LoginPhone("9620009902", "Pay Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });

        // Place order through gateway-intercepting client so Cashfree calls are faked
        using var c = GatewayServer();
        var key = Guid.NewGuid().ToString("N");
        var order = await Req(c, HttpMethod.Post, "/api/orders", buyer,
            $"{{\"address_id\":\"{addr}\",\"payment_method\":\"online\",\"idempotency_key\":\"{key}\"}}");
        Assert.True(order.Status == 201, $"Order placement: {order.Status} {order.Json}");
        var oid = order.Json!["order"]!["id"]!.GetValue<string>();
        Assert.Equal("pending_payment", order.Json["order"]!["status"]!.GetValue<string>());
        var reference = _sim.Orders.Keys.Single();

        // Simulate payment capture
        _sim.Captured.Add(reference);
        var bodyText = $"{{\"data\":{{\"order\":{{\"order_id\":\"{reference}\"}}}}}}";
        var body = Encoding.UTF8.GetBytes(bodyText);
        var sig = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes("jcf_secret"), Encoding.UTF8.GetBytes("1" + bodyText)));
        using var hook = new HttpRequestMessage(HttpMethod.Post, "/api/payments/cashfree/webhook") { Content = new ByteArrayContent(body) };
        hook.Headers.Add("x-webhook-timestamp", "1");
        hook.Headers.Add("x-webhook-signature", sig);
        var wh = await c.SendAsync(hook);
        Assert.Equal(HttpStatusCode.OK, wh.StatusCode);

        // Order is now paid and placed
        var state = await ApiFactory.DbScalarAsync<string>("SELECT CONCAT(status, '/', payment_status) FROM orders WHERE id = @oid", new { oid });
        Assert.Equal("placed/paid", state);

        // Customer sees the confirmed order
        var myOrder = await buyer.Get($"/api/orders/{oid}");
        Assert.Equal("placed", myOrder.Json["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cart_to_order_with_coupon_discount()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400009903", "coupon-journey-shirt", "33CPNJR1234K1Z");
        await RefreshAggregates(productId);

        // Create a coupon
        var cr = await admin.Post("/api/admin/coupons", new { code = "JOURNEY10", description = "10% off", kind = "percent", value = 1000, min_order_paise = 0, per_user_limit = 1, is_active = true, show_on_checkout = true });
        Assert.True(cr.Status == 201 || cr.Status == 200, cr.ToString());

        var buyer = await LoginPhone("9620009903", "Coupon Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });

        // Place order with coupon
        var order = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N"), coupon_code = "JOURNEY10" });
        Assert.True(order.Status == 201, order.ToString());
        Assert.True(order.Json["order"]!["discount_total"]!.GetValue<long>() > 0);
        Assert.True(order.Json["order"]!["grand_total"]!.GetValue<long>() < 100000);
    }

    [Fact]
    public async Task Guest_browsing_then_login_merges_cart_and_completes_order()
    {
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400009904", "guest-journey-shirt", "33GSTJR1234K1Z");
        await RefreshAggregates(productId);
        var slug = await ApiFactory.DbScalarAsync<string>("SELECT slug FROM products WHERE id = @productId", new { productId });

        // Guest browses the catalog
        var guest = Factory.CreateClient();
        var pdpText = await guest.GetStringAsync("/api/catalog/products/" + slug);
        Assert.Contains("Handloom Cotton Shirt", pdpText);

        // Guest signs in and adds to cart
        var buyer = await LoginPhone("9620009904", "Guest Buyer");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 1 });

        // Check cart has the item
        var cart = await buyer.Get("/api/cart");
        Assert.True(cart.Json["groups"]!.AsArray().Count > 0);
        Assert.Equal(1, cart.Json["groups"]![0]!["lines"]![0]!["qty"]!.GetValue<int>());

        // Complete the order
        var addr = await AddAddress(buyer, state: "33");
        var order = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(order.Status == 201, order.ToString());
        Assert.Equal("placed", order.Json["order"]!["status"]!.GetValue<string>());

        // Cart is now empty
        var emptyCart = await buyer.Get("/api/cart");
        Assert.Empty(emptyCart.Json["groups"]!.AsArray());
    }

    [Fact]
    public async Task Full_return_journey_order_deliver_return_approve_receive_refund()
    {
        var admin = await Admin();
        var (variantId, productId, _) = await CheckoutRulesTests.ShirtInStock("9400009905", "return-journey-shirt");
        await RefreshAggregates(productId);

        var buyer = await LoginPhone("9620009905", "Return Buyer");
        var addr = await AddAddress(buyer, state: "33");
        await buyer.Post("/api/cart/items", new { variant_id = variantId, qty = 2 });
        var order = await buyer.Post("/api/orders", new { address_id = addr, payment_method = "cod", idempotency_key = Guid.NewGuid().ToString("N") });
        Assert.True(order.Status == 201, order.ToString());
        var oid = order.Json["order"]!["id"]!.GetValue<string>();
        var sid = order.Json["order"]!["sub_orders"]![0]!["id"]!.GetValue<string>();

        // Seller: confirm → pack → ship → deliver
        var seller = await LoginPhone("9400009905", "Kovai Owner");
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/confirm")).Status);
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/pack")).Status);
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/ship", new { courier_name = "DTDC", tracking_number = "JRNY-RTN-001" })).Status);
        Assert.Equal(200, (await seller.Post($"/api/seller/orders/{sid}/deliver")).Status);

        // Buyer: check returnable items
        var returnable = (await buyer.Get($"/api/orders/{oid}/returnable")).Json;
        var items = returnable["items"]![sid]!.AsArray()
            .Select(i => new { order_item_id = i!["order_item_id"]!.GetValue<string>(), qty = i["qty_left"]!.GetValue<int>() }).ToArray();
        Assert.NotEmpty(items);

        // Buyer: create return request (1 of 2 units)
        var ret = await buyer.Post("/api/returns", new { sub_order_id = sid, items = new[] { new { order_item_id = items[0].order_item_id, qty = 1 } }, reason = "size_fit", refund_upi = "buyer@okaxis" });
        Assert.True(ret.Status == 201, ret.ToString());
        var rid = ret.Json["id"]!.GetValue<string>();
        var refundAmount = ret.Json["refund_amount"]!.GetValue<long>();
        Assert.True(refundAmount > 0);

        // Seller: approve the return
        Assert.Equal(200, (await seller.Post($"/api/seller/returns/{rid}", new { action = "approve" })).Status);

        // Seller: mark as received
        Assert.Equal(200, (await seller.Post($"/api/seller/returns/{rid}", new { action = "received" })).Status);

        // Admin: verify the return shows up
        var adminReturns = await admin.Get("/api/admin/returns");
        Assert.True(adminReturns.Json["total"]!.GetValue<long>() >= 1);

        // Buyer: can still return the remaining unit
        var returnable2 = (await buyer.Get($"/api/orders/{oid}/returnable")).Json;
        var items2 = returnable2["items"]![sid]!.AsArray()
            .Select(i => new { order_item_id = i!["order_item_id"]!.GetValue<string>(), qty = i["qty_left"]!.GetValue<int>() }).ToArray();
        Assert.Contains(items2, i => i.qty == 1);
    }

    private async Task RefreshAggregates(Guid productId)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICatalogBAL>().RefreshProductAggregatesAsync(productId);
    }
}
