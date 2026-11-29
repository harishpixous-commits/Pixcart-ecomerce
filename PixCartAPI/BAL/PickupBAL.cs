using System.Text.Json.Nodes;
using BAL.Interface;
using DAL;
using Model.DomainModel;
using Utils;
using Utils.Interface;

namespace BAL;

/// <summary>A seller's warehouse is offered when the marketplace switch is on, the warehouse is active, the seller allowed pickup there,
/// and it holds enough stock for every line of that seller's package (a package is never split for pickup).</summary>
public class PickupBAL(ICartBAL cart, IGrowthBAL growth, IMySqlDapperHelper db) : IPickupBAL
{
    public async Task<JsonObject> OptionsAsync(Guid userId)
    {
        if (!((JsonObject)(await growth.GetAsync())["store_pickup"]!)["enabled"]!.GetValue<bool>())
            return new JsonObject { ["enabled"] = false, ["packages"] = new JsonArray() };
        var packages = new JsonArray();
        foreach (var g in (await cart.LoadCartAsync(userId)).GroupBy(l => l.Seller.Id))
        {
            var lines = g.ToList();
            var warehouses = await db.QueryAsync<WarehouseModel>(
                "SELECT * FROM warehouses WHERE seller_id = @sid AND is_active = 1 AND pickup_enabled = 1 ORDER BY is_default DESC, code", new { sid = g.Key });
            var points = new JsonArray();
            foreach (var w in warehouses)
            {
                var variantIds = lines.Select(l => l.Variant.Id).ToArray();
                var have = (await db.QueryAsync<InventoryLevelModel>(
                    "SELECT * FROM inventory_levels WHERE warehouse_id = @wid AND variant_id IN @variantIds", new { wid = w.Id, variantIds })).ToDictionary(r => r.VariantId, r => r.Quantity);
                if (lines.All(l => have.GetValueOrDefault(l.Variant.Id) >= l.Item.Qty))
                    points.Add(new JsonObject
                    {
                        ["warehouse_id"] = w.Id.ToString(), ["name"] = w.Name, ["line1"] = w.Line1, ["line2"] = w.Line2, ["city"] = w.City,
                        ["state_code"] = w.StateCode, ["pincode"] = w.Pincode, ["hours"] = w.PickupHours, ["contact_phone"] = w.ContactPhone,
                    });
            }
            var items = new JsonArray();
            foreach (var l in lines) items.Add(new JsonObject { ["variant_id"] = l.Variant.Id.ToString(), ["title"] = l.Product.Title, ["qty"] = l.Item.Qty });
            packages.Add(new JsonObject
            {
                ["seller_id"] = g.Key.ToString(), ["seller_name"] = lines[0].Seller.DisplayName, ["can_pick_up"] = points.Count > 0, ["points"] = points, ["items"] = items,
            });
        }
        return new JsonObject { ["enabled"] = true, ["packages"] = packages };
    }

    public async Task<JsonObject> PointAsync(Guid? warehouseId)
    {
        var wh = warehouseId is null ? null : (await db.QueryAsync<WarehouseModel>("SELECT * FROM warehouses WHERE id = @warehouseId", new { warehouseId })).FirstOrDefault();
        return new JsonObject
        {
            ["name"] = wh?.Name ?? "", ["line1"] = wh?.Line1 ?? "", ["line2"] = wh?.Line2 ?? "", ["city"] = wh?.City ?? "",
            ["pincode"] = wh?.Pincode ?? "", ["hours"] = wh?.PickupHours ?? "", ["contact_phone"] = wh?.ContactPhone ?? "",
        };
    }

    public async Task<Dictionary<Guid, WarehouseModel>> ChosenPointsAsync(IReadOnlyList<CartBAL.CartLine> lines, IReadOnlyDictionary<string, string>? pickup)
    {
        var outp = new Dictionary<Guid, WarehouseModel>();
        if (pickup is null || pickup.Count == 0) return outp;
        if (!((JsonObject)(await growth.GetAsync())["store_pickup"]!)["enabled"]!.GetValue<bool>())
            throw new AppException("Store pickup is not available right now", "pickup_off");
        foreach (var (sellerKey, whKey) in pickup)
        {
            if (!Guid.TryParse(sellerKey, out var sellerId) || !Guid.TryParse(whKey, out var whId))
                throw new AppException("Choose a pickup point from the list", "pickup_invalid");
            var items = lines.Where(l => l.Seller.Id == sellerId).ToList();
            var wh = (await db.QueryAsync<WarehouseModel>(
                "SELECT * FROM warehouses WHERE id = @whId AND seller_id = @sellerId AND is_active = 1 AND pickup_enabled = 1", new { whId, sellerId })).FirstOrDefault();
            if (items.Count == 0 || wh is null) throw new AppException("That pickup point is not available", "pickup_invalid");
            var variantIds = items.Select(l => l.Variant.Id).ToArray();
            var have = (await db.QueryAsync<InventoryLevelModel>(
                "SELECT * FROM inventory_levels WHERE warehouse_id = @wid AND variant_id IN @variantIds", new { wid = wh.Id, variantIds })).ToDictionary(r => r.VariantId, r => r.Quantity);
            if (!items.All(l => have.GetValueOrDefault(l.Variant.Id) >= l.Item.Qty))
                throw new AppException("That pickup point does not have everything in stock", "pickup_no_stock");
            outp[sellerId] = wh;
        }
        return outp;
    }
}
