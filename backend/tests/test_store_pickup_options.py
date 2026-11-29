"""Store pickup step 2a: the read-only list of packages in the cart that can be collected, and where."""
from __future__ import annotations

from tests.conftest import login_phone
from tests.test_phase2_money import setup
from tests.test_store_pickup_setup import _wh


async def test_pickup_options_follow_the_switch_the_warehouse_flag_and_stock(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    buyer = await login_phone(client, "9876543901", name="Pickup Buyer")
    sv, pv = shirt["variants"][0]["id"], phone["variants"][0]["id"]
    await buyer.post("/api/cart/items", {"variant_id": sv, "qty": 2})
    await buyer.post("/api/cart/items", {"variant_id": pv, "qty": 1})
    assert (await client.get("/api/checkout/pickup-options")).status_code == 401

    off = (await buyer.get("/api/checkout/pickup-options")).json()
    assert off == {"enabled": False, "packages": []}

    await admin.put("/api/admin/growth/settings", {"store_pickup": {"enabled": True}})
    on = (await buyer.get("/api/checkout/pickup-options")).json()
    assert on["enabled"] is True and len(on["packages"]) == 2 and not any(p["can_pick_up"] for p in on["packages"])  # no warehouse allows it yet

    whs = (await tn.post("/api/seller/warehouses", _wh(pickup_enabled=True, pickup_hours="Mon to Sat, 10am to 6pm"))).json()
    blr = next(w for w in whs if w["code"] == "BLR1")
    on = (await buyer.get("/api/checkout/pickup-options")).json()
    tn_pkg = next(p for p in on["packages"] if p["seller_name"] == "Kovai Textiles")
    assert tn_pkg["can_pick_up"] is False  # the new warehouse has no stock

    main = next(w for w in whs if w["is_default"])
    assert (await tn.post("/api/seller/inventory/transfer", {"variant_id": sv, "from_warehouse_id": main["id"], "to_warehouse_id": blr["id"], "quantity": 1})).status_code == 200
    assert next(p for p in (await buyer.get("/api/checkout/pickup-options")).json()["packages"] if p["seller_name"] == "Kovai Textiles")["can_pick_up"] is False  # 1 of 2

    await tn.post("/api/seller/inventory/transfer", {"variant_id": sv, "from_warehouse_id": main["id"], "to_warehouse_id": blr["id"], "quantity": 1})
    on = (await buyer.get("/api/checkout/pickup-options")).json()
    tn_pkg = next(p for p in on["packages"] if p["seller_name"] == "Kovai Textiles")
    assert tn_pkg["can_pick_up"] is True and tn_pkg["points"][0]["warehouse_id"] == blr["id"] and tn_pkg["points"][0]["hours"] == "Mon to Sat, 10am to 6pm"
    assert next(p for p in on["packages"] if p["seller_name"] == "Mysuru Mart")["can_pick_up"] is False

    await tn.put(f"/api/seller/warehouses/{blr['id']}", _wh(pickup_enabled=True, is_active=False))
    assert next(p for p in (await buyer.get("/api/checkout/pickup-options")).json()["packages"] if p["seller_name"] == "Kovai Textiles")["can_pick_up"] is False
