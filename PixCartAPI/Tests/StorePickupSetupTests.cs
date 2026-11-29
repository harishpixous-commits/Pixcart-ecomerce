using System.Text.Json.Nodes;
namespace Tests;
public class StorePickupSetupTests(ApiFactory f) : ApiTest(f)
{
    private static JsonObject Wh(Action<JsonObject>? more = null)
    {
        var w = new JsonObject { ["code"] = "pick", ["name"] = "Synthetic Pickup Hub", ["line1"] = "1 Synthetic Road", ["city"] = "Coimbatore", ["state_code"] = "33", ["pincode"] = "641001" };
        more?.Invoke(w);
        return w;
    }

    [Fact]
    public async Task Store_pickup_is_off_by_default_and_warehouses_carry_pickup_options()
    {
        var admin = await Admin();
        var g = (await admin.Get("/api/admin/growth/settings")).Json;
        Assert.False(g["settings"]!["store_pickup"]!["enabled"]!.GetValue<bool>());
        Assert.False(g["defaults"]!["store_pickup"]!["enabled"]!.GetValue<bool>());

        var u = await LoginPhone("9892000091", "Pickup Seller");
        var sid = (await u.Post("/api/seller/register", new { display_name = "Pickup Store" })).Json["id"]!.GetValue<string>();
        await ApiFactory.DbExecAsync("UPDATE sellers SET status='approved' WHERE id=@sid", new { sid });
        var r = await u.Post("/api/seller/warehouses", Wh());
        Assert.True(r.Status == 201, r.Text);
        var w = r.Json.AsArray().Single(x => x!["code"]!.GetValue<string>() == "PICK")!;
        Assert.False(w["pickup_enabled"]!.GetValue<bool>()); Assert.Equal("", w["pickup_hours"]!.GetValue<string>());
        var id = w["id"]!.GetValue<string>();

        r = await u.Put($"/api/seller/warehouses/{id}", Wh(x => { x["pickup_enabled"] = true; x["pickup_hours"] = "Mon to Sat, 10am to 6pm"; }));
        Assert.True(r.Status == 200, r.Text);
        w = (await u.Get("/api/seller/warehouses")).Json.AsArray().Single(x => x!["id"]!.GetValue<string>() == id)!;
        Assert.True(w["pickup_enabled"]!.GetValue<bool>()); Assert.Equal("Mon to Sat, 10am to 6pm", w["pickup_hours"]!.GetValue<string>());

        Assert.Equal(422, (await u.Put($"/api/seller/warehouses/{id}", Wh(x => x["pickup_hours"] = new string('x', 121)))).Status);
        Assert.Equal(422, (await u.Put($"/api/seller/warehouses/{id}", Wh(x => x["pickup_enabled"] = "yes"))).Status);
        await u.Put($"/api/seller/warehouses/{id}", Wh());
        w = (await u.Get("/api/seller/warehouses")).Json.AsArray().Single(x => x!["id"]!.GetValue<string>() == id)!;
        Assert.False(w["pickup_enabled"]!.GetValue<bool>());

        Assert.Equal(200, (await admin.Put("/api/admin/growth/settings", new { store_pickup = new { enabled = true } })).Status);
        Assert.True((await admin.Get("/api/admin/growth/settings")).Json["settings"]!["store_pickup"]!["enabled"]!.GetValue<bool>());
    }
}
