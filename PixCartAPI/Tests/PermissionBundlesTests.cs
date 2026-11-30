using BAL;
using DAL;
using Microsoft.Extensions.DependencyInjection;
using Model.Constants;
using Utils;
namespace Tests;
/// <summary>Permission bundles (named sets of permissions to start a role from) and the role cache that follows a change made elsewhere.</summary>
public class PermissionBundlesTests(ApiFactory f) : ApiTest(f)
{
    [Fact]
    public void Every_bundle_uses_only_real_permissions()
    {
        foreach (var (code, b) in Permissions.Bundles) Assert.True(b.Permissions.All(Permissions.All.Contains), code);
    }

    [Fact]
    public async Task Bundles_are_listed_and_add_their_permissions_to_a_role()
    {
        var admin = await Admin();
        var got = (await admin.Get("/api/admin/permission-bundles")).Json["items"]!.AsArray();
        var fin = got.Single(b => b!["code"]!.GetValue<string>() == "finance_team")!["permissions"]!.AsArray().Select(p => p!.GetValue<string>()).ToHashSet();
        Assert.Superset(new HashSet<string> { "refunds", "payouts", "reports" }, fin);

        var r = await admin.Post("/api/admin/roles", new { name = "Money desk", permissions = new[] { "orders" }, bundles = new[] { "finance_team" } });
        Assert.True(r.Status == 201, r.Text);
        var perms = r.Json["permissions"]!.AsArray().Select(p => p!.GetValue<string>()).ToHashSet();
        Assert.Superset(new HashSet<string> { "orders", "refunds", "payouts", "reports", "audit", "dashboard" }, perms);
        var code = r.Json["code"]!.GetValue<string>();
        var r2 = await admin.Put($"/api/admin/roles/{code}", new { name = "Money desk", permissions = Array.Empty<string>(), bundles = new[] { "order_desk" } });
        Assert.True(r2.Status == 200, r2.Text);
        var p2 = r2.Json["permissions"]!.AsArray().Select(p => p!.GetValue<string>()).ToHashSet();
        Assert.Contains("support", p2);
        Assert.DoesNotContain("refunds", p2);
        var bad = await admin.Post("/api/admin/roles", new { name = "Bad bundle", bundles = new[] { "nope" } });
        Assert.True(bad.Status == 400 && bad.ErrorCode == "unknown_bundle", bad.Text);
    }

    [Fact]
    public async Task A_bundle_cannot_hand_out_permissions_the_person_lacks()
    {
        var admin = await Admin();
        var r = await admin.Post("/api/admin/roles", new { name = "Bundle lead", permissions = new[] { "staff" } });
        var lead = await Staff(admin, "bundlelead@kadai.in", r.Json["code"]!.GetValue<string>(), "Warehouse@2026x");
        Assert.Equal(200, (await lead.Get("/api/admin/permission-bundles")).Status);
        var sneaky = await lead.Post("/api/admin/roles", new { name = "Sneaky money", bundles = new[] { "finance_team" } });
        Assert.True(sneaky.Status == 403 && sneaky.Text.Contains("payouts"), sneaky.Text);
        Assert.Equal(403, (await lead.Post("/api/admin/roles", new { name = "Desk copy", bundles = new[] { "order_desk" } })).Status);
    }

    [Fact]
    public async Task A_role_change_made_elsewhere_is_seen_without_waiting()
    {
        var admin = await Admin();
        var r = await admin.Post("/api/admin/roles", new { name = "Cache probe", permissions = new[] { "orders" } });
        var code = r.Json["code"]!.GetValue<string>();
        using var scope = Factory.Services.CreateScope();
        var access = new AccessBAL(scope.ServiceProvider.GetRequiredService<AccountDAL>(), null!, new AppSettings { Environment = "production" }); // the cache is bypassed only in tests
        var user = new Model.DomainModel.UserModel { Id = Guid.NewGuid(), IsAdmin = true, AdminRole = code };
        var before = await access.PermissionsForAsync(user);
        Assert.Contains("orders", before);
        Assert.DoesNotContain("support", before);   // now cached
        // another process edits the role: this one is not told (no Invalidate call)
        await ApiFactory.DbExecAsync("UPDATE admin_roles SET permissions = '[\"dashboard\",\"orders\",\"support\"]', updated_at = UTC_TIMESTAMP(6) + INTERVAL 1 SECOND WHERE code = @code", new { code });
        Assert.Contains("support", await access.PermissionsForAsync(user));
    }

    [Fact]
    public async Task The_permission_list_says_when_the_feature_behind_a_permission_is_off()
    {
        var admin = await Admin();
        static Dictionary<string, bool> Flags(Res r) => r.Json["items"]!.AsArray().ToDictionary(p => p!["code"]!.GetValue<string>(), p => p!["module_on"]!.GetValue<bool>());
        Assert.All(Flags(await admin.Get("/api/admin/permissions")), kv => Assert.True(kv.Value, kv.Key));
        var off = await admin.Put("/api/admin/shop-assistant/settings", new { enabled = false });
        Assert.True(off.Status == 200, off.Text);
        var f = Flags(await admin.Get("/api/admin/permissions"));
        Assert.False(f["shop_assistant"]); Assert.False(f["shop_assistant_kb"]); Assert.False(f["shop_assistant_chats"]);
        Assert.True(f["orders"]); Assert.True(f["delivery"]);
    }
}
