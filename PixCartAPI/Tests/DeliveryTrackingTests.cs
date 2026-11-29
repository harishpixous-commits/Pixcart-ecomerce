using System.Text.Json.Nodes;
using BAL.Interface;
using DAL;
using Microsoft.Extensions.DependencyInjection;
using Utils.Interface;

namespace Tests;

/// <summary>
/// A package our own delivery partners carry: what the customer sees of the trip on the order page, and what
/// cancelling the package does to the partner's trip.
/// </summary>
public class DeliveryTrackingTests(ApiFactory factory) : ApiTest(factory)
{
    private sealed record FleetPackage(Guid OrderId, Guid PackageId, Guid TripId, Guid PartnerId);

    [Fact]
    public async Task Order_page_shows_the_partner_and_the_code_only_while_the_package_is_with_the_partner()
    {
        var shopper = await LoginPhone("9882000001", "Tracking Shopper");
        var package = await SeedFleetPackageAsync(shopper, "9882000009", packageStatus: "packed", tripStatus: "accepted");

        var view = await TrackingAsync(shopper, package);
        Assert.Equal("accepted", view["assignment"]!["status"]!.GetValue<string>());
        Assert.Null(view["assignment"]!["fee"]);                                      // the partner's pay stays private
        Assert.Equal("Tracking Partner", view["partner"]!["name"]!.GetValue<string>());
        Assert.Equal("9882000009", view["partner"]!["phone"]!.GetValue<string>());   // on the trip: the number is shown
        Assert.Null(view["otp"]);                                                     // not picked up yet: no code

        await SetTripStatusAsync(package.TripId, "on_the_way");
        view = await TrackingAsync(shopper, package);
        Assert.Equal("4321", view["otp"]!.GetValue<string>());
        Assert.False(view["can_rate"]!.GetValue<bool>());

        await SetTripStatusAsync(package.TripId, "delivered");
        view = await TrackingAsync(shopper, package);
        Assert.Equal("", view["partner"]!["phone"]!.GetValue<string>());             // after the trip the number is hidden
        Assert.Null(view["otp"]);
        Assert.True(view["can_rate"]!.GetValue<bool>());

        var stranger = await LoginPhone("9882000002");
        Assert.Equal(404, (await stranger.Get($"/api/orders/{package.OrderId}")).Status);
    }

    [Fact]
    public async Task Cancelling_before_pickup_stops_the_trip()
    {
        var shopper = await LoginPhone("9882000011", "Cancel Shopper");
        var package = await SeedFleetPackageAsync(shopper, "9882000019", packageStatus: "packed", tripStatus: "accepted");

        var cancel = await shopper.Post($"/api/orders/{package.OrderId}/cancel", new { reason = "Ordered by mistake", sub_order_id = package.PackageId });
        Assert.True(cancel.Status == 200, cancel.ToString());

        Assert.Equal("cancelled", await ApiFactory.DbScalarAsync<string>("SELECT status FROM delivery_assignments WHERE id=@id", new { id = package.TripId }));
        Assert.Contains("Do not pick it up", await ApiFactory.DbScalarAsync<string>("SELECT reject_reason FROM delivery_assignments WHERE id=@id", new { id = package.TripId }));
        Assert.Equal(0, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM delivery_assignments WHERE sub_order_id=@id AND kind='return'", new { id = package.PackageId }));
    }

    [Fact]
    public async Task Cancelling_after_pickup_sends_the_package_back_to_the_store()
    {
        var shopper = await LoginPhone("9882000021", "Return Shopper");
        var package = await SeedFleetPackageAsync(shopper, "9882000029", packageStatus: "shipped", tripStatus: "on_the_way");

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
            var orders = scope.ServiceProvider.GetRequiredService<OrdersDAL>();
            var ordersBal = scope.ServiceProvider.GetRequiredService<IOrdersBAL>();
            await using var uow = await db.BeginAsync();
            var sub = await orders.GetSubAsync(package.PackageId) ?? throw new InvalidOperationException("package missing");
            await ordersBal.CancelSubOrderAsync(sub, "admin", "Returned to origin", uow);
            await uow.CommitAsync();
        }

        Assert.Equal("cancelled", await ApiFactory.DbScalarAsync<string>("SELECT status FROM delivery_assignments WHERE id=@id", new { id = package.TripId }));
        Assert.Contains("Bring the package back to the store", await ApiFactory.DbScalarAsync<string>("SELECT reject_reason FROM delivery_assignments WHERE id=@id", new { id = package.TripId }));
        Assert.Equal("picked", await ApiFactory.DbScalarAsync<string>(
            "SELECT status FROM delivery_assignments WHERE sub_order_id=@id AND kind='return' AND delivery_boy_id=@partner AND picked_at IS NOT NULL",
            new { id = package.PackageId, partner = package.PartnerId }));
    }

    // ------------------------------------------------------------------------------------------------------- helpers

    [Fact]
    public async Task A_delivery_partner_registers_fills_the_checklist_and_is_locked_once_submitted()
    {
        using var bitmap = new SkiaSharp.SKBitmap(400, 400); bitmap.Erase(SkiaSharp.SKColors.Red); using var image = SkiaSharp.SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); var png = encoded.ToArray();
        var pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");
        var rider = await LoginPhone("9600000401", "Selvi Kumar");
        var opts = await Factory.Browser().Get("/api/delivery/options");
        Assert.True(opts.Json["registration_open"]!.GetValue<bool>());
        Assert.Equal("not_registered", (await rider.Get("/api/delivery/me")).ErrorCode);
        Assert.Equal(422, (await rider.Post("/api/delivery/register", new { name = "Selvi Kumar", vehicle_no = "HELLO" })).Status);
        var r = await rider.Post("/api/delivery/register", new { name = "Selvi Kumar", city = "Coimbatore", vehicle_type = "scooter", vehicle_no = "tn38 cd 4321" });
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal("draft", r.Json["kyc_status"]!.GetValue<string>());
        Assert.Equal("TN38 CD 4321", r.Json["vehicle_no"]!.GetValue<string>());
        Assert.Equal(409, (await rider.Post("/api/delivery/register", new { name = "Again" })).Status);

        var p = (await rider.Get("/api/delivery/me")).Json;
        Assert.False(p["can_submit"]!.GetValue<bool>());
        var missing = p["checklist"]!.AsArray().Where(i => !i!["done"]!.GetValue<bool>()).Select(i => i!["key"]!.GetValue<string>()).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "bank", "id_proof", "license", "photo", "profile" }, missing);
        Assert.Equal("incomplete", (await rider.Post("/api/delivery/me/submit")).ErrorCode);

        Assert.Equal("invalid_id", (await rider.Put("/api/delivery/me", new { id_proof_type = "pan", id_proof_no = "12345" })).ErrorCode);
        p = (await rider.Put("/api/delivery/me", new { address = "4 Lake View, Saibaba Colony", license_no = "tn38 20190054321", id_proof_type = "aadhaar", id_proof_no = "2345 6789 0123" })).Json;
        Assert.Equal("0123", p["id_proof_last4"]!.GetValue<string>());
        Assert.Equal("TN38 20190054321", p["license_no"]!.GetValue<string>());

        Task<Res> Upload(string kind, byte[] bytes, string name, string type)
        {
            var form = new MultipartFormDataContent(); var part = new ByteArrayContent(bytes); part.Headers.ContentType = new(type); form.Add(part, "file", name);
            return rider.B.SendAsync(HttpMethod.Post, $"/api/delivery/me/docs/{kind}", form, rider.Token);
        }
        Assert.Equal(200, (await Upload("photo", png, "me.png", "image/png")).Status);
        foreach (var kind in new[] { "license", "id_proof" }) { var up = await Upload(kind, pdf, "d.pdf", "application/pdf"); Assert.True(up.Status == 200, up.ToString()); }
        Assert.Equal(422, (await Upload("passport", pdf, "d.pdf", "application/pdf")).Status);
        Assert.Equal(200, (await rider.Get("/api/delivery/me/docs/license")).Status);
        var other = await LoginPhone("9600000402", "Someone Else");
        Assert.Equal(404, (await other.Get("/api/delivery/me/docs/license")).Status);

        Assert.Equal("account_mismatch", (await rider.Put("/api/delivery/me/bank", new { holder = "Selvi Kumar", account_number = "123456789012", confirm_account_number = "123456789013", ifsc = "SBIN0001234" })).ErrorCode);
        Assert.Equal("invalid_upi", (await rider.Put("/api/delivery/me/bank", new { holder = "Selvi Kumar", upi = "not a upi" })).ErrorCode);
        var b = (await rider.Put("/api/delivery/me/bank", new { holder = "Selvi Kumar", upi = "selvi@okaxis" })).Json["bank"]!;
        Assert.True(b["set"]!.GetValue<bool>());
        Assert.Equal("selvi@okaxis", b["upi"]!.GetValue<string>());

        Assert.Equal(403, (await rider.Post("/api/delivery/me/online", new { online = true })).Status);   // not approved yet
        var sub = await rider.Post("/api/delivery/me/submit");
        Assert.True(sub.Status == 200, sub.ToString());
        Assert.Equal("submitted", sub.Json["kyc_status"]!.GetValue<string>());
        Assert.False(sub.Json["editable"]!.GetValue<bool>());
        Assert.Equal("locked", (await rider.Put("/api/delivery/me", new { vehicle_no = "TN 38 ZZ 9999" })).ErrorCode);
        Assert.Equal(200, (await rider.Put("/api/delivery/me", new { address = "New address, Coimbatore" })).Status);

        var admin = await Admin();
        try
        {
            Assert.Equal(200, (await admin.Put("/api/admin/delivery/settings", new { registration_open = false })).Status);
            var late = await LoginPhone("9600000403", "Late Comer");
            Assert.Equal("registration_closed", (await late.Post("/api/delivery/register", new { name = "Late Comer" })).ErrorCode);
        }
        finally { await admin.Put("/api/admin/delivery/settings", new { registration_open = true }); }
    }

    [Fact]
    public async Task A_partner_hands_over_only_with_the_right_otp_a_photo_and_the_exact_cash()
    {
        var shopper = await LoginPhone("9882000021", "Handover Shopper");
        var package = await SeedFleetPackageAsync(shopper, "9882000029", "shipped", "reached");
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET items_total = 100000, total = 100000 WHERE id = @id", new { id = package.PackageId });
        var partner = LastPartner!;
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        Task<Res> Deliver(string otp, string cash, bool photo = true)
        {
            var form = new MultipartFormDataContent { { new StringContent(otp), "otp" }, { new StringContent(cash), "cod_collected" }, { new StringContent("cash"), "cod_method" } };
            if (photo) { var part = new ByteArrayContent(png); part.Headers.ContentType = new("image/png"); form.Add(part, "photo", "door.png"); }
            return partner.B.SendAsync(HttpMethod.Post, $"/api/delivery/trips/{package.TripId}/deliver", form, partner.Token);
        }
        var r = await Deliver("9999", "100000"); Assert.True(r.Status == 400, r.ToString()); Assert.Equal("wrong_otp", r.ErrorCode);
        r = await Deliver("4321", "100000", photo: false); Assert.True(r.Status == 400, r.ToString()); Assert.Equal("proof_required", r.ErrorCode);
        r = await Deliver("4321", "90000"); Assert.True(r.Status == 400, r.ToString()); Assert.Equal("cod_mismatch", r.ErrorCode);
        Assert.Equal("shipped", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @id", new { id = package.PackageId }));
        r = await Deliver("4321", "100000"); Assert.True(r.Status == 200, r.ToString());
        Assert.Equal("delivered", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @id", new { id = package.PackageId }));
        Assert.Equal(100000, await ApiFactory.DbScalarAsync<long>("SELECT cod_collected FROM delivery_assignments WHERE id = @id", new { id = package.TripId }));
        r = await Deliver("4321", "100000"); Assert.True(r.Status == 409, r.ToString()); Assert.Equal("invalid_step", r.ErrorCode);   // a second hand-over is refused
    }

    [Fact]
    public async Task Handing_over_three_times_at_once_and_staff_marking_delivered_ends_in_one_delivery()
    {
        var admin = await Admin();
        var shopper = await LoginPhone("9882000041", "Race Handover Shopper");
        var package = await SeedFleetPackageAsync(shopper, "9882000049", "shipped", "reached");
        await ApiFactory.DbExecAsync("UPDATE sub_orders SET items_total = 100000, total = 100000 WHERE id = @id", new { id = package.PackageId });
        var partner = LastPartner!;
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        Task<Res> Deliver()
        {
            var form = new MultipartFormDataContent { { new StringContent("4321"), "otp" }, { new StringContent("100000"), "cod_collected" }, { new StringContent("cash"), "cod_method" } };
            var part = new ByteArrayContent(png); part.Headers.ContentType = new("image/png"); form.Add(part, "photo", "door.png");
            return partner.B.SendAsync(HttpMethod.Post, $"/api/delivery/trips/{package.TripId}/deliver", form, partner.Token);
        }
        var res = await Task.WhenAll(Deliver(), Deliver(), Deliver(), admin.Post($"/api/admin/sub-orders/{package.PackageId}/deliver"));
        var bad = res.Where(r => r.Status >= 500).Select(r => r.ToString()).ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
        Assert.Equal("delivered", await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @id", new { id = package.PackageId }));
        Assert.Equal(1, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM order_events WHERE sub_order_id = @id AND to_status = 'delivered'", new { id = package.PackageId }));
    }

    [Fact]
    public async Task Partner_failing_staff_cancelling_the_trip_and_the_package_cancel_at_once_give_no_server_error()
    {
        var admin = await Admin();
        var shopper = await LoginPhone("9882000051", "Race Fail Shopper");
        var package = await SeedFleetPackageAsync(shopper, "9882000059", "shipped", "on_the_way");
        var partner = LastPartner!;
        var res = await Task.WhenAll(
            partner.Post($"/api/delivery/trips/{package.TripId}/fail", new { reason = "not_available", note = "Nobody opened" }),
            partner.Post($"/api/delivery/trips/{package.TripId}/fail", new { reason = "not_available", note = "Nobody opened" }),
            admin.Post($"/api/admin/delivery/assignments/{package.TripId}/cancel", new { reason = "Partner unreachable" }),
            admin.Post($"/api/admin/sub-orders/{package.PackageId}/cancel", new { reason = "Customer asked to cancel" }),
            admin.Post($"/api/admin/sub-orders/{package.PackageId}/deliver"));
        var bad = res.Where(r => r.Status >= 500).Select(r => r.ToString()).ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
        Assert.Contains(await ApiFactory.DbScalarAsync<string>("SELECT status FROM sub_orders WHERE id = @id", new { id = package.PackageId }), new[] { "shipped", "delivered", "cancelled" });
    }

    [Fact]
    public async Task Offer_expiry_sweeps_and_partner_accepts_at_once_never_fail_with_a_server_error()
    {
        var shopper = await LoginPhone("9882000101", "Sweep Shopper");
        var jobs = new List<(Api Partner, Guid Trip)>();
        for (var n = 0; n < 4; n++)
        {
            var package = await SeedFleetPackageAsync(shopper, "98832" + new string((char)(48 + n), 5), packageStatus: "packed", tripStatus: "offered");
            await ApiFactory.DbExecAsync("UPDATE delivery_assignments SET accepted_at = NULL, assigned_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 10 MINUTE), expires_at = DATE_SUB(UTC_TIMESTAMP(6), INTERVAL 1 MINUTE) WHERE id = @id", new { id = package.TripId });
            jobs.Add((LastPartner!, package.TripId));
        }
        async Task<string> Sweep()
        {
            try { using var scope = Factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<IDeliveryFleetBAL>().SweepExpiredAsync(); return "ok"; }
            catch (Exception e) { return e.Message; }
        }
        var tasks = new List<Task<string>> { Sweep(), Sweep() };
        tasks.AddRange(jobs.Select(j => j.Partner.Post($"/api/delivery/offers/{j.Trip}/accept").ContinueWith(t => t.Result.Status >= 500 ? t.Result.ToString() : "ok")));
        var all = await Task.WhenAll(tasks);
        Assert.All(all, x => Assert.Equal("ok", x));
    }

    /// <summary>An order with one package carried by our delivery fleet, a partner and that partner's trip.</summary>
    private Api? LastPartner;

    private async Task<FleetPackage> SeedFleetPackageAsync(Api shopper, string partnerPhone, string packageStatus, string tripStatus)
    {
        var sellerUser = await LoginPhone(partnerPhone[..^1] + "8", "Tracking Seller");
        var sellerId = Guid.Parse((await sellerUser.Post("/api/seller/register", new { display_name = $"Tracking Store {partnerPhone[^3..]}" })).Json["id"]!.GetValue<string>());
        var partnerUser = await LoginPhone(partnerPhone, "Tracking Partner");
        LastPartner = partnerUser;
        var package = new FleetPackage(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var now = DateTime.UtcNow;

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        var orders = scope.ServiceProvider.GetRequiredService<OrdersDAL>();
        var partners = scope.ServiceProvider.GetRequiredService<DeliveryDAL>();
        await partners.InsertPartnerAsync(new()
        {
            Id = package.PartnerId, UserId = Guid.Parse(partnerUser.Id), Name = "Tracking Partner", Phone = partnerPhone, VehicleType = "bike",
            VehicleNo = "TN01AB1234", KycStatus = "approved", BankDetails = "{}", IsActive = true, CreatedAt = now, UpdatedAt = now,
        });
        await using (var uow = await db.BeginAsync())
        {
            await orders.InsertOrderAsync(new()
            {
                Id = package.OrderId, Number = "TRACK-" + partnerPhone[^4..], UserId = Guid.Parse(shopper.Id), Status = "placed", PaymentMethod = "cod",
                PaymentStatus = "cod", ShipTo = """{"city": "Chennai", "lat": 13.0418, "lng": 80.2341}""", Currency = "INR", FxRate = 1, Fees = "[]",
                IdempotencyKey = Guid.NewGuid().ToString(), CreatedAt = now, UpdatedAt = now,
            }, uow);
            await orders.InsertSubOrderAsync(new()
            {
                Id = package.PackageId, OrderId = package.OrderId, SellerId = sellerId, Number = "TRACK-" + partnerPhone[^4..] + "-1",
                Status = packageStatus, SettlementStatus = "not_due", CreatedAt = now, UpdatedAt = now,
            }, uow);
            await uow.ExecuteAsync("UPDATE sub_orders SET shipping_provider='fleet', delivery_otp='4321', ready_for_pickup_at=@now WHERE id=@id",
                new { now, id = package.PackageId });
            await uow.ExecuteAsync(
                "INSERT INTO delivery_assignments (id, order_id, sub_order_id, delivery_boy_id, mode, kind, status, reject_reason, assigned_at, accepted_at, " +
                "status_at, cod_amount, cod_collected, cod_method, proof_photo, fee_paise, fail_reason, rating_comment, created_at) " +
                "VALUES (@trip, @order, @package, @partner, 'auto', 'delivery', @status, '', @now, @now, @now, 0, 0, '', '', 3000, '', '', @now)",
                new { trip = package.TripId, order = package.OrderId, package = package.PackageId, partner = package.PartnerId, status = tripStatus, now });
            await uow.CommitAsync();
        }
        return package;
    }

    private static async Task<JsonNode> TrackingAsync(Api shopper, FleetPackage package)
    {
        var order = await shopper.Get($"/api/orders/{package.OrderId}");
        Assert.True(order.Status == 200, order.ToString());
        return order.Json["fleet"]![package.PackageId.ToString()] ?? throw new InvalidOperationException("no tracking for the package");
    }

    private static Task SetTripStatusAsync(Guid tripId, string status) =>
        ApiFactory.DbExecAsync("UPDATE delivery_assignments SET status=@status WHERE id=@tripId", new { status, tripId });
}
