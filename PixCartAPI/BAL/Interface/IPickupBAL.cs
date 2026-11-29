using System.Text.Json.Nodes;

namespace BAL.Interface;

/// <summary>Store pickup, step 2a: which seller packages in the cart could be collected, and from where. Read only.</summary>
public interface IPickupBAL
{
    Task<JsonObject> OptionsAsync(Guid userId);
}
