using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using API.Infrastructure;
using BAL.Interface;
using DAL;
using Microsoft.AspNetCore.Mvc;
using Utils;

namespace API.Controllers;

/// <summary>
/// Checkout (reference: the checkout routes of routers/orders.py — same paths, bodies and payload). The quote shows
/// the bill the shopper will pay: cart totals, delivery and COD fees, the marketplace's own fees, the tip, an optional
/// coupon, and whether cash on delivery is allowed for this amount.
/// </summary>
[ApiController]
[Route("/api/checkout")]
[SignedIn]
public class CheckoutController(IPickupBAL pickup, ICartBAL cart, IFeesBAL fees, ICouponsBAL coupons, IRateLimitBAL limits, IPlatformSettingsBAL platform, AddressDAL addresses, ICurrentUser current) : ControllerBase
{
    public sealed record QuoteIn(
        [param: Required] Guid AddressId,
        [param: RegularExpression("^(cod|online)$")] string PaymentMethod = "online",
        [param: MaxLength(30)] string? CouponCode = null,
        [param: Range(0, 500_000)] int TipPaise = 0,
        [param: MaxLength(20)] Dictionary<string, string>? Pickup = null);

    /// <summary>Which packages in the cart can be collected from the seller's warehouse (empty while store pickup is off).</summary>
    [HttpGet("pickup-options")]
    public async Task<JsonObject> PickupOptions() => await pickup.OptionsAsync((await current.RequireAsync()).Id);

    /// <summary>The checkout quote (reference: POST /api/checkout/quote).</summary>
    [HttpPost("quote")]
    public async Task<JsonObject> Quote(QuoteIn body)
    {
        var user = await current.RequireAsync();
        var address = await addresses.GetAsync(body.AddressId);
        if (address is null || address.UserId != user.Id || address.IsDeleted) throw new NotFoundException("Address");
        var cfg = await platform.GetAsync();
        var ck = await fees.GetAsync();
        // a typed code is checked first: a free delivery code changes the delivery fee in the bill below
        BAL.CouponsBAL.Result? typedRes = null; string? typedErr = null;
        if (!string.IsNullOrWhiteSpace(body.CouponCode))
        {
            var missKey = $"coupon-miss:{user.Id}";   // wrong codes are counted so a code cannot be brute-forced: 30 an hour
            if (await limits.IsOverAsync(missKey, 30, 3600)) typedErr = "Too many wrong coupon codes. Please try again in a while.";
            else
            {
                try { typedRes = await coupons.EvaluateAsync(body.CouponCode, user.Id, await cart.LoadCartAsync(user.Id)); }
                catch (AppException exc) { typedErr = exc.Message; await limits.CountAsync(missKey); }
            }
        }
        var picked = await pickup.ChosenPointsAsync(await cart.LoadCartAsync(user.Id), body.Pickup);
        var view = await cart.ViewAsync(user.Id, address.Pincode, address.StateCode, typedRes?.FreeShipping ?? false, picked.Keys.ToHashSet());
        var summary = view["summary"]!.AsObject();
        var codFee = body.PaymentMethod == "cod" ? cfg.Int("cod_fee_paise") : 0;
        summary["cod_fee"] = codFee;
        summary["grand_total"] = summary["grand_total"]!.GetValue<long>() + codFee;
        long tip;
        try { tip = BAL.FeesBAL.TipAmount(ck, body.TipPaise); }
        catch (AppException) { tip = 0; }
        summary["tip"] = tip;
        summary["grand_total"] = summary["grand_total"]!.GetValue<long>() + tip;
        view["address"] = new JsonObject
        {
            ["instructions"] = address.Instructions,
            ["lat"] = address.Lat is { } lat ? (double)lat : null,
            ["lng"] = address.Lng is { } lng ? (double)lng : null,
        };
        view["coupon"] = null;
        if (!string.IsNullOrWhiteSpace(body.CouponCode))
        {
            if (typedRes is not null)
            {
                var res = typedRes;
                view["coupon"] = new JsonObject { ["code"] = res.Coupon.Code, ["discount"] = res.Discount, ["description"] = res.Coupon.Description, ["error"] = null };
                if (res.FreeShipping) view["coupon"]!["free_shipping"] = true;
                summary["grand_total"] = summary["grand_total"]!.GetValue<long>() - res.Discount;
                summary["coupon_discount"] = res.Discount;
            }
            else view["coupon"] = new JsonObject { ["code"] = body.CouponCode.Trim().ToUpperInvariant(), ["discount"] = 0, ["error"] = typedErr };
        }
        else if (cfg.Bool("feature_coupons"))
        {
            var auto = await coupons.BestAutomaticAsync(user.Id, await cart.LoadCartAsync(user.Id));
            if (auto is not null)
            {
                view["coupon"] = new JsonObject { ["code"] = auto.Coupon.Code, ["discount"] = auto.Discount, ["description"] = auto.Coupon.Description, ["error"] = null, ["automatic"] = true };
                summary["grand_total"] = summary["grand_total"]!.GetValue<long>() - auto.Discount;
                summary["coupon_discount"] = auto.Discount;
            }
            var nudge = await coupons.VolumeNudgeAsync(user.Id, await cart.LoadCartAsync(user.Id));
            if (nudge is not null)
            {
                var hints = new JsonArray { nudge };
                if (view["hints"] is JsonArray old) foreach (var h in old.ToList()) hints.Add(h!.DeepClone());
                while (hints.Count > 3) hints.RemoveAt(3);
                view["hints"] = hints;
            }
        }
        view["cod_allowed"] = cfg.Bool("cod_enabled") && summary["grand_total"]!.GetValue<long>() <= cfg.Int("cod_max_order_paise");
        view["address_id"] = address.Id.ToString();
        return view;
    }
}
