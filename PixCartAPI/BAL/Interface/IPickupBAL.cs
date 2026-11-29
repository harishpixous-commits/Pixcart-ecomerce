using System.Text.Json.Nodes;

namespace BAL.Interface;

/// <summary>Store pickup, step 2a: which seller packages in the cart could be collected, and from where. Read only.</summary>
public interface IPickupBAL
{
    Task<JsonObject> OptionsAsync(Guid userId);

    /// <summary>Step 3: where and when the customer collects a package (empty strings when the warehouse is gone).</summary>
    Task<JsonObject> PointAsync(Guid? warehouseId);

    /// <summary>Checks the shopper's choices (seller id to warehouse id) against the same rules as OptionsAsync. Returns seller id to warehouse;
    /// anything that does not qualify is refused, never quietly turned into delivery.</summary>
    Task<Dictionary<Guid, Model.DomainModel.WarehouseModel>> ChosenPointsAsync(IReadOnlyList<CartBAL.CartLine> lines, IReadOnlyDictionary<string, string>? pickup);
}
