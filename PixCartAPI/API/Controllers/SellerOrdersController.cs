using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using API.Infrastructure;
using BAL.Interface;
using Microsoft.AspNetCore.Mvc;
using Utils;

namespace API.Controllers;

/// <summary>
/// The seller's order queues (reference: routers/seller_orders.py — same paths and payload): list, detail, confirm,
/// pack, ship with their own courier or hand the package to our delivery partners, deliver, invoices and labels.
/// </summary>
[ApiController]
[Route("/api/seller")]
[SignedIn]
public class SellerOrdersController(IOrdersBAL orders, IDeliveryFleetBAL fleet, ICurrentUser current, IShippingBAL shipping) : ControllerBase
{
    /// <summary>The order queues (reference: GET /api/seller/orders).</summary>
    [HttpGet("orders")]
    public async Task<JsonObject> List(
        [FromQuery] string? status, [FromQuery] string q = "", [FromQuery] int page = 1,
        [FromQuery(Name = "page_size")] int pageSize = 20)
    {
        if (q.Length > 40) throw new AppException("q must be at most 40 characters", "validation", 422);
        if (page < 1 || pageSize < 1 || pageSize > 100)
            throw new AppException("page must be at least 1 and page_size between 1 and 100", "validation", 422);
        var user = await current.RequireAsync();
        return await orders.SellerListAsync(await orders.RequireSellerAsync(user, approved: false), status, q, page, pageSize);
    }

    /// <summary>One package (reference: GET /api/seller/orders/{sub_id}).</summary>
    [HttpGet("orders/{subId}")]
    public async Task<JsonObject> Get(Guid subId)
    {
        var user = await current.RequireAsync();
        var seller = await orders.RequireSellerAsync(user, approved: false);
        var data = await orders.SellerGetAsync(seller, subId);
        data["fleet"] = await fleet.FleetInfoAsync(seller, subId);
        return data;
    }

    /// <summary>Hand the packed order to the own delivery fleet (reference: POST /api/seller/orders/{sub_id}/ready-for-pickup).</summary>
    [HttpPost("orders/{subId}/ready-for-pickup")]
    public async Task<JsonObject> ReadyForPickup(Guid subId)
    {
        var user = await current.RequireAsync();
        var seller = await orders.RequireSellerAsync(user, approved: true);
        var pickup = await orders.SellerPickupReadyAsync(user, seller, subId); // a store-pickup package waits at the counter
        if (pickup is not null)
        {
            pickup["fleet"] = await fleet.FleetInfoAsync(seller, subId);
            return pickup;
        }
        return await fleet.ReadyForPickupAsync(user, seller, subId);
    }

    /// <summary>Store pickup: the customer gives the handover code and the package is delivered (reference: POST /api/seller/orders/{sub_id}/handover).</summary>
    [HttpPost("orders/{subId}/handover")]
    public async Task<JsonObject> Handover(Guid subId, HandoverIn body)
    {
        var user = await current.RequireAsync();
        var seller = await orders.RequireSellerAsync(user, approved: true);
        var data = await orders.SellerHandoverAsync(user, seller, subId, body.Code);
        data["fleet"] = await fleet.FleetInfoAsync(seller, subId);
        return data;
    }

    /// <summary>Store pickup: give the customer extra days to collect, once per package (POST /api/seller/orders/{sub_id}/extend-pickup-hold).</summary>
    [HttpPost("orders/{subId}/extend-pickup-hold")]
    public async Task<JsonObject> ExtendPickupHold(Guid subId, ExtendHoldIn body)
    {
        var user = await current.RequireAsync();
        var seller = await orders.RequireSellerAsync(user, approved: true);
        var data = await orders.SellerExtendPickupHoldAsync(user, seller, subId, body.Days);
        data["fleet"] = await fleet.FleetInfoAsync(seller, subId);
        return data;
    }

    /// <summary>Take the order back from the fleet before pickup (reference: POST /api/seller/orders/{sub_id}/use-courier).</summary>
    [HttpPost("orders/{subId}/use-courier")]
    public async Task<JsonObject> UseCourier(Guid subId)
    {
        var user = await current.RequireAsync();
        return await fleet.UseCourierAsync(user, await orders.RequireSellerAsync(user, approved: true), subId);
    }

    [HttpPost("orders/{subId}/book-courier")]
    public async Task<JsonObject> BookCourier(Guid subId)
    {
        var user=await current.RequireAsync();return await shipping.BookAsync(user,await orders.RequireSellerAsync(user,true),subId);
    }

    /// <summary>Accept the order (reference: POST /api/seller/orders/{sub_id}/confirm).</summary>
    [HttpPost("orders/{subId}/confirm")]
    public Task<JsonObject> Confirm(Guid subId) => Act(subId, "confirmed");

    /// <summary>Mark it packed (reference: POST /api/seller/orders/{sub_id}/pack).</summary>
    [HttpPost("orders/{subId}/pack")]
    public Task<JsonObject> Pack(Guid subId) => Act(subId, "packed");

    /// <summary>Hand it to a courier (reference: POST /api/seller/orders/{sub_id}/ship).</summary>
    [HttpPost("orders/{subId}/ship")]
    public Task<JsonObject> Ship(Guid subId, ShipIn body) =>
        Act(subId, "shipped", $"{body.CourierName.Trim()} {body.TrackingNumber.Trim()}", body);

    /// <summary>The seller's dashboard numbers (reference: GET /api/seller/dashboard).</summary>
    [HttpGet("dashboard")]
    public async Task<JsonObject> Dashboard()
    {
        var user = await current.RequireAsync();
        return await orders.SellerDashboardAsync(await orders.RequireSellerAsync(user, approved: false));
    }

    /// <summary>Delivered packages and their settlement (reference: GET /api/seller/earnings).</summary>
    [HttpGet("earnings")]
    public async Task<JsonObject> Earnings([FromQuery] int page = 1, [FromQuery(Name = "page_size")] int pageSize = 25)
    {
        if (page < 1 || pageSize < 1 || pageSize > 100)
            throw new AppException("page must be at least 1 and page_size between 1 and 100", "validation", 422);
        var user = await current.RequireAsync();
        return await orders.SellerEarningsAsync(await orders.RequireSellerAsync(user, approved: false), page, pageSize);
    }

    /// <summary>Cancel a package not yet shipped (reference: POST /api/seller/orders/{sub_id}/reject).</summary>
    [HttpPost("orders/{subId}/reject")]
    public async Task<JsonObject> Reject(Guid subId, RejectIn body)
    {
        var user = await current.RequireAsync();
        return await orders.SellerRejectAsync(user, await orders.RequireSellerAsync(user, approved: false), subId,
            body.Reason, body.Note, body.OutOfStockItems ?? []);
    }

    /// <summary>The seller's own courier brought a shipped package back (reference: POST /api/seller/orders/{sub_id}/rto).</summary>
    [HttpPost("orders/{subId}/rto")]
    public async Task<JsonObject> Rto(Guid subId, RtoIn body)
    {
        var user = await current.RequireAsync();
        return await orders.SellerRtoAsync(user, await orders.RequireSellerAsync(user, approved: true), subId, body.Note);
    }

    /// <summary>Mark it delivered (reference: POST /api/seller/orders/{sub_id}/deliver).</summary>
    [HttpPost("orders/{subId}/deliver")]
    public Task<JsonObject> Deliver(Guid subId) => Act(subId, "delivered", "Marked delivered by seller");

    private async Task<JsonObject> Act(Guid subId, string dst, string note = "", ShipIn? ship = null)
    {
        var user = await current.RequireAsync();
        var seller = await orders.RequireSellerAsync(user, approved: true);
        await fleet.GuardSellerActAsync(seller, subId, dst); // the fleet owns ship/deliver on its packages
        var data = await orders.SellerActAsync(user, seller, subId, dst, note,
            ship?.CourierName.Trim(), ship?.TrackingNumber.Trim(), ship is null ? null : ship.TrackingUrl ?? "");
        data["fleet"] = await fleet.FleetInfoAsync(seller, subId);
        return data;
    }

    public sealed record RejectIn(
        [param: Required, RegularExpression("^(out_of_stock|cannot_ship_to_pincode|pricing_error|other)$")] string Reason = "",
        [param: StringLength(200)] string Note = "",
        [param: MaxLength(100)] List<Guid>? OutOfStockItems = null);

    public sealed record HandoverIn(
        [param: Required, RegularExpression(@"^\d{6}$")] string Code = "");

    public sealed record ExtendHoldIn(
        [param: Range(1, 60)] int Days = 0);

    public sealed record RtoIn(
        [param: StringLength(200)] string Note = "");

    public sealed record ShipIn(
        [param: Required, StringLength(60, MinimumLength = 2)] string CourierName = "",
        [param: Required, StringLength(60, MinimumLength = 4), RegularExpression(@"^[A-Za-z0-9\-]+$")] string TrackingNumber = "",
        [param: Url, StringLength(300)] string? TrackingUrl = null);
}
