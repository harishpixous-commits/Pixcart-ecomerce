using BAL.Interface;
using System.Text.Json.Nodes;
using Utils;
using Utils.Interface;
namespace BAL;

/// <summary>Loyalty points (mirror of services/loyalty.py). Points are earned once per delivered package: points_per_100 for
/// every full 100 rupees of goods (items total). Off unless staff switch loyalty on in Admin → Growth.</summary>
public static class LoyaltyPoints
{
    public static string Tier(JsonObject cfg, long lifetime) =>
        cfg.Int("tier_gold_points") > 0 && lifetime >= cfg.Int("tier_gold_points") ? "gold"
        : cfg.Int("tier_silver_points") > 0 && lifetime >= cfg.Int("tier_silver_points") ? "silver" : "member";

    /// <summary>Extra points a tier earns on top of the normal rate. 0 for members and while unset.</summary>
    public static int BonusPercent(JsonObject cfg, string tier) => tier == "gold" ? cfg.Int("gold_bonus_percent") : tier == "silver" ? cfg.Int("silver_bonus_percent") : 0;

    /// <summary>Points for a published review of a package the member received (review_points, 0 = off). Once per delivered package
    /// (one 'adjust' row per package) and only for a review of at least review_min_chars. Returns the points given.</summary>
    public static async Task<int> AwardReviewAsync(IUnitOfWork uow, Guid reviewId)
    {
        var saved = JsonHelper.Object(await uow.ExecuteScalarAsync<string>("SELECT CAST(`value` AS CHAR) FROM platform_settings WHERE `key` = 'growth'"));
        var cfg = (JsonObject)DAL.SettingsDAL.Merge(BAL.GrowthBAL.Defaults(), saved)["loyalty"]!;
        var points = cfg.Int("review_points");
        if (!cfg.Bool("enabled") || points <= 0) return 0;
        var r = await uow.QueryFirstOrDefaultAsync<(Guid UserId, Guid? SubOrderId, string Status, bool Verified, string Body, string Title)?>(
            "SELECT r.user_id AS UserId, r.sub_order_id AS SubOrderId, r.status AS Status, r.verified AS Verified, r.body AS Body, p.title AS Title FROM reviews r JOIN products p ON p.id = r.product_id WHERE r.id = @reviewId", new { reviewId });
        if (r is null || r.Value.Status != "published" || !r.Value.Verified || r.Value.SubOrderId is null) return 0;
        if (r.Value.Body.Trim().Length < cfg.Int("review_min_chars")) return 0;
        var done = await uow.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM loyalty_ledger WHERE sub_order_id = @sub AND kind = 'adjust'", new { sub = r.Value.SubOrderId });
        if (done > 0) return 0;
        var note = ("Review bonus: " + r.Value.Title); if (note.Length > 200) note = note[..200];
        await uow.ExecuteAsync(
            "INSERT INTO loyalty_ledger (id, user_id, sub_order_id, kind, points, note, created_at) VALUES (@id, @userId, @sub, 'adjust', @points, @note, @now)",
            new { id = Guid.NewGuid(), userId = r.Value.UserId, sub = r.Value.SubOrderId, points, note, now = DateTime.UtcNow });
        return points;
    }

    /// <summary>Takes back the bonus of a review staff hid (once; never below a zero balance). Returns the points taken.</summary>
    public static async Task<int> TakeBackReviewAsync(IUnitOfWork uow, Guid reviewId)
    {
        var r = await uow.QueryFirstOrDefaultAsync<(Guid UserId, Guid? SubOrderId)?>("SELECT user_id AS UserId, sub_order_id AS SubOrderId FROM reviews WHERE id = @reviewId", new { reviewId });
        if (r is null || r.Value.SubOrderId is null) return 0;
        var sub = r.Value.SubOrderId;
        var given = await uow.ExecuteScalarAsync<int?>("SELECT points FROM loyalty_ledger WHERE sub_order_id = @sub AND kind = 'adjust' AND user_id = @uid AND note LIKE 'Review bonus%' LIMIT 1", new { sub, uid = r.Value.UserId });
        if (given is null or <= 0) return 0;
        if (await uow.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM loyalty_ledger WHERE sub_order_id = @sub AND kind = 'reverse'", new { sub }) > 0) return 0;
        var balance = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @uid", new { uid = r.Value.UserId });
        var take = (int)Math.Min(given.Value, balance);
        if (take <= 0) return 0;
        await uow.ExecuteAsync(
            "INSERT INTO loyalty_ledger (id, user_id, sub_order_id, kind, points, note, created_at) VALUES (@id, @uid, @sub, 'reverse', @points, 'Review bonus taken back (review hidden)', @now)",
            new { id = Guid.NewGuid(), uid = r.Value.UserId, sub, points = -take, now = DateTime.UtcNow });
        return take;
    }

    public static bool TierFreeDelivery(JsonObject cfg, string tier) =>
        (tier == "gold" && (cfg.Bool("gold_free_delivery") || cfg.Bool("silver_free_delivery"))) || (tier == "silver" && cfg.Bool("silver_free_delivery"));

    /// <summary>True when the member's tier carries free delivery (Admin → Growth → Loyalty). Off by default; gold keeps what silver gets.</summary>
    public static async Task<bool> FreeDeliveryAsync(IMySqlDapperHelper db, Guid userId)
    {
        var saved = JsonHelper.Object(await db.QueryFirstOrDefaultAsync<string>("SELECT CAST(`value` AS CHAR) FROM platform_settings WHERE `key` = 'growth'"));
        var cfg = (JsonObject)DAL.SettingsDAL.Merge(BAL.GrowthBAL.Defaults(), saved)["loyalty"]!;
        if (!cfg.Bool("enabled") || !(cfg.Bool("silver_free_delivery") || cfg.Bool("gold_free_delivery"))) return false;
        var lifetime = await db.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId AND points > 0", new { userId });
        var tier = Tier(cfg, lifetime);
        return TierFreeDelivery(cfg, tier);
    }

    /// <summary>Credits the points for a delivered package inside the caller's transaction. Returns the points credited.</summary>
    public static async Task<int> EarnAsync(IUnitOfWork uow, Guid subId, string subNumber, long itemsTotal, Guid userId)
    {
        var saved = JsonHelper.Object(await uow.ExecuteScalarAsync<string>("SELECT CAST(`value` AS CHAR) FROM platform_settings WHERE `key` = 'growth'"));
        var cfg = (JsonObject)DAL.SettingsDAL.Merge(BAL.GrowthBAL.Defaults(), saved)["loyalty"]!;
        if (!cfg.Bool("enabled") || cfg.Int("points_per_100") == 0) return 0;
        var points = (int)(itemsTotal / 10000 * cfg.Int("points_per_100"));
        if (points <= 0) return 0;
        var done = await uow.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM loyalty_ledger WHERE sub_order_id = @subId AND kind = 'earn'", new { subId });
        if (done > 0) return 0;
        var lifetime = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId AND points > 0", new { userId });
        var bonus = BonusPercent(cfg, Tier(cfg, lifetime));
        points = (int)((long)points * (100 + bonus) / 100);
        var note = "Delivered package " + subNumber + (bonus > 0 ? $" (+{bonus}% tier bonus)" : "");
        if (cfg.Int("first_order_points") > 0 && await uow.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM loyalty_ledger WHERE user_id = @userId AND kind = 'earn'", new { userId }) == 0)
        {
            points += cfg.Int("first_order_points"); // the member's first delivered package
            note += $" (+{cfg.Int("first_order_points")} first order bonus)";
        }
        await uow.ExecuteAsync(
            "INSERT INTO loyalty_ledger (id, user_id, sub_order_id, kind, points, note, created_at) VALUES (@id, @userId, @subId, 'earn', @points, @note, @now)",
            new { id = Guid.NewGuid(), userId, subId, points, note, now = DateTime.UtcNow });
        return points;
    }

    /// <summary>Takes back the share of a package's earned points that matches what has been returned (call after returned_total is
    /// updated). Safe to repeat: only the not-yet-reversed part is taken. Never takes the balance below zero. Returns the points taken.</summary>
    public static async Task<int> ReverseForReturnAsync(IUnitOfWork uow, Guid subId, string subNumber, long itemsTotal, long returnedTotal, Guid userId)
    {
        var earned = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE sub_order_id = @subId AND kind = 'earn'", new { subId });
        if (earned == 0 || itemsTotal == 0) return 0;
        var target = earned * Math.Min(returnedTotal, itemsTotal) / itemsTotal;
        var prefix = "Returned items, package " + subNumber;
        var done = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(-points),0) FROM loyalty_ledger WHERE user_id = @userId AND kind = 'reverse' AND note LIKE @like", new { userId, like = prefix + "%" });
        var balance = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId", new { userId });
        var take = Math.Min(target - done, balance);
        if (take <= 0) return 0;
        await uow.ExecuteAsync("INSERT INTO loyalty_ledger (id, user_id, sub_order_id, kind, points, note, created_at) VALUES (@id, @userId, NULL, 'reverse', @points, @note, @now)",
            new { id = Guid.NewGuid(), userId, points = (int)-take, note = prefix, now = DateTime.UtcNow });
        return (int)take;
    }

    public const int RedeemDays = 30;
    public const string CodePrefix = "LP";

    private static async Task<JsonObject> LoyaltyCfgAsync(IUnitOfWork uow)
    {
        var saved = JsonHelper.Object(await uow.ExecuteScalarAsync<string>("SELECT CAST(`value` AS CHAR) FROM platform_settings WHERE `key` = 'growth'"));
        return (JsonObject)DAL.SettingsDAL.Merge(BAL.GrowthBAL.Defaults(), saved)["loyalty"]!;
    }

    /// <summary>Turns points into a single-use platform-funded flat coupon, applied at checkout like any coupon (mirror of loyalty.redeem).
    /// The cart must be at least discount / max_redeem_percent. Unused after 30 days: the points come back.</summary>
    public static async Task<JsonObject> RedeemAsync(IUnitOfWork uow, Guid userId, int points)
    {
        var cfg = await LoyaltyCfgAsync(uow);
        if (!cfg.Bool("enabled")) throw new AppException("Loyalty points are not available right now.", "loyalty_off");
        if (points < cfg.Int("min_redeem_points")) throw new AppException($"Redeem at least {cfg.Int("min_redeem_points")} points at a time.", "below_minimum");
        await uow.ExecuteScalarAsync<int>("SELECT 1 FROM users WHERE id = @userId FOR UPDATE", new { userId }); // one person's redeems queue up
        await RestoreExpiredAsync(uow, userId);
        var balance = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId FOR UPDATE", new { userId });
        if (points > balance) throw new AppException("You do not have that many points.", "balance_too_low");
        var discount = (long)points * cfg.Int("point_value_paise");
        var minOrder = (discount * 100 + cfg.Int("max_redeem_percent") - 1) / cfg.Int("max_redeem_percent");
        var now = DateTime.UtcNow;
        var code = CodePrefix + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));
        await uow.ExecuteAsync(
            "INSERT INTO coupons (id, code, description, kind, value, min_order_paise, ends_at, usage_limit, per_user_limit, used_count, funded_by, first_order_only, is_active, show_on_checkout, only_user_id) " +
            "VALUES (@id, @code, 'Loyalty points', 'flat', @discount, @minOrder, @ends, 1, 1, 0, 'platform', 0, 1, 0, @userId)",
            new { id = Guid.NewGuid(), userId, code, discount, minOrder, ends = now.AddDays(RedeemDays) });
        await uow.ExecuteAsync("INSERT INTO loyalty_ledger (id, user_id, sub_order_id, kind, points, note, created_at) VALUES (@id, @userId, NULL, 'redeem', @points, @note, @now)",
            new { id = Guid.NewGuid(), userId, points = -points, note = "Redeemed for coupon " + code, now });
        return new JsonObject { ["code"] = code, ["discount_paise"] = discount, ["min_order_paise"] = minOrder, ["valid_days"] = RedeemDays, ["balance"] = balance - points };
    }

    /// <summary>Gives back the points of a redeemed coupon that ran out unused (once per coupon).</summary>
    public static async Task<int> RestoreExpiredAsync(IUnitOfWork uow, Guid userId)
    {
        var now = DateTime.UtcNow; var back = 0;
        var rows = await uow.QueryAsync<(int Points, string Note)>("SELECT points AS Points, note AS Note FROM loyalty_ledger WHERE user_id = @userId AND kind = 'redeem'", new { userId });
        foreach (var (pts, note) in rows.ToList())
        {
            var code = note[(note.LastIndexOf(' ') + 1)..];
            if (!code.StartsWith(CodePrefix)) continue;
            var marker = $"Coupon {code} expired unused";
            if (await uow.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM loyalty_ledger WHERE user_id = @userId AND kind = 'reverse' AND note = @marker", new { userId, marker }) > 0) continue;
            var live = await uow.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM coupons WHERE code = @code AND used_count = 0 AND ends_at IS NOT NULL AND ends_at <= @now", new { code, now });
            if (live == 0) continue;
            await uow.ExecuteAsync("INSERT INTO loyalty_ledger (id, user_id, sub_order_id, kind, points, note, created_at) VALUES (@id, @userId, NULL, 'reverse', @points, @marker, @now)",
                new { id = Guid.NewGuid(), userId, points = -pts, marker, now });
            back += -pts;
        }
        return back + await ExpireOldAsync(uow, userId);
    }

    /// <summary>Points not used within expiry_days lapse (Admin → Growth → Loyalty, 0 = never). Oldest points are spent first, so what lapses is
    /// what was earned before the cut-off minus everything spent or lost since. One negative row; the next call finds nothing left. Returns the points that lapsed.</summary>
    public const int ExpiryWarnDays = 30;

    /// <summary>Points earned on or before the cut-off that the member has not spent (oldest points are spent first), never more than the balance.</summary>
    public static async Task<long> LapsingAsync(IMySqlDapperHelper db, Guid userId, DateTime cutoff)
    {
        var old = await db.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId AND points > 0 AND created_at <= @cutoff", new { userId, cutoff });
        var spent = await db.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(-points),0) FROM loyalty_ledger WHERE user_id = @userId AND points < 0", new { userId });
        var balance = await db.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId", new { userId });
        return Math.Max(0, Math.Min(balance, old - spent));
    }

    /// <summary>Points that lapse within the next ExpiryWarnDays days (0 when expiry is off), so the Rewards page can warn the member.</summary>
    public static async Task<long> ExpiringSoonAsync(IMySqlDapperHelper db, Guid userId, JsonObject cfg) =>
        !cfg.Bool("enabled") || cfg.Int("expiry_days") <= 0 ? 0 : await LapsingAsync(db, userId, DateTime.UtcNow.AddDays(-cfg.Int("expiry_days") + ExpiryWarnDays));

    /// <summary>One in-app note and email per member whose points lapse within ExpiryWarnDays (expiry_reminder, off by default). Not sent again
    /// while the last one is less than that many days old. Returns the notes sent.</summary>
    public static async Task<int> SendExpiryRemindersAsync(IMySqlDapperHelper db, ICatalogNotifyBAL notify, int batch = 200)
    {
        var saved = JsonHelper.Object(await db.ExecuteScalarAsync<string>("SELECT CAST(`value` AS CHAR) FROM platform_settings WHERE `key` = 'growth'"));
        var cfg = (JsonObject)DAL.SettingsDAL.Merge(BAL.GrowthBAL.Defaults(), saved)["loyalty"]!;
        if (!cfg.Bool("enabled") || cfg.Int("expiry_days") <= 0 || !cfg.Bool("expiry_reminder")) return 0;
        var now = DateTime.UtcNow;
        var soon = now.AddDays(-cfg.Int("expiry_days") + ExpiryWarnDays);
        var users = (await db.QueryAsync<Guid>("SELECT DISTINCT user_id FROM loyalty_ledger WHERE points > 0 AND created_at <= @soon LIMIT @batch", new { soon, batch })).ToList();
        var sent = 0;
        foreach (var uid in users)
        {
            var points = await ExpiringSoonAsync(db, uid, cfg);
            if (points <= 0) continue;
            var recent = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notifications WHERE user_id = @uid AND event = 'points_expiring' AND channel = 'inapp' AND created_at > @since", new { uid, since = now.AddDays(-ExpiryWarnDays) });
            if (recent > 0) continue;
            await notify.NotifyUserAsync(uid, "points_expiring", new Dictionary<string, string> { ["points"] = points.ToString(), ["days"] = ExpiryWarnDays.ToString() }, "/rewards");
            sent++;
        }
        return sent;
    }

    /// <summary>The programme at a glance for Admin → Growth → Loyalty: points members hold (what the shop owes in rewards) and the last 30 days.</summary>
    public static async Task<JsonObject> OverviewAsync(IMySqlDapperHelper db)
    {
        var saved = JsonHelper.Object(await db.ExecuteScalarAsync<string>("SELECT CAST(`value` AS CHAR) FROM platform_settings WHERE `key` = 'growth'"));
        var cfg = (JsonObject)DAL.SettingsDAL.Merge(BAL.GrowthBAL.Defaults(), saved)["loyalty"]!;
        var since = DateTime.UtcNow.AddDays(-30);
        var members = await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM (SELECT user_id FROM loyalty_ledger GROUP BY user_id HAVING SUM(points) > 0) b");
        var held = await db.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(b.bal), 0) FROM (SELECT SUM(points) AS bal FROM loyalty_ledger GROUP BY user_id HAVING SUM(points) > 0) b");
        async Task<long> Total(string where) => await db.ExecuteScalarAsync<long>($"SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE created_at >= @since AND {where}", new { since });
        return new JsonObject
        {
            ["enabled"] = cfg.Bool("enabled"), ["members_with_points"] = members, ["points_held"] = held, ["value_held_paise"] = held * cfg.Int("point_value_paise"),
            ["earned_30d"] = await Total("kind = 'earn'"), ["redeemed_30d"] = -await Total("kind = 'redeem'"),
            ["expired_30d"] = -await Total("kind = 'reverse' AND note LIKE 'Points expired%'"),
        };
    }

    public static async Task<int> ExpireOldAsync(IUnitOfWork uow, Guid userId)
    {
        var cfg = await LoyaltyCfgAsync(uow);
        var days = cfg.Int("expiry_days");
        if (!cfg.Bool("enabled") || days <= 0) return 0;
        var cutoff = DateTime.UtcNow.AddDays(-days);
        var old = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId AND points > 0 AND created_at <= @cutoff", new { userId, cutoff });
        var spent = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(-points),0) FROM loyalty_ledger WHERE user_id = @userId AND points < 0", new { userId });
        var balance = await uow.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(points),0) FROM loyalty_ledger WHERE user_id = @userId", new { userId });
        var lapse = (int)Math.Min(balance, Math.Max(0, old - spent));
        if (lapse <= 0) return 0;
        await uow.ExecuteAsync("INSERT INTO loyalty_ledger (id, user_id, sub_order_id, kind, points, note, created_at) VALUES (@id, @userId, NULL, 'reverse', @points, @note, @now)",
            new { id = Guid.NewGuid(), userId, points = -lapse, note = $"Points expired (not used within {days} days)", now = DateTime.UtcNow });
        return lapse;
    }
}
