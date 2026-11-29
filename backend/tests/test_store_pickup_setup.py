"""Step 1 of store pickup: a marketplace switch (off) and a per-warehouse pickup option with hours. Nothing in checkout changes yet."""
from __future__ import annotations

from tests.conftest import valid_gstin
from tests.test_phase2_money import setup


def _wh(**extra):
    return {"code": "BLR1", "name": "Bengaluru hub", "line1": "5 Industrial Area", "city": "Bengaluru", "state_code": "29", "pincode": "560058",
            "gstin": valid_gstin("29", "KOVAI1234K"), **extra}


async def test_store_pickup_is_off_by_default_and_warehouses_carry_pickup_options(client, admin, categories):
    tn, _ka, _shirt, _phone = await setup(client, admin, categories)
    got = (await admin.get("/api/admin/growth/settings")).json()
    assert got["settings"]["store_pickup"]["enabled"] is False and got["defaults"]["store_pickup"]["enabled"] is False

    whs = (await tn.post("/api/seller/warehouses", _wh())).json()
    blr = next(w for w in whs if w["code"] == "BLR1")
    assert blr["pickup_enabled"] is False and blr["pickup_hours"] == ""

    whs = (await tn.put(f"/api/seller/warehouses/{blr['id']}", _wh(pickup_enabled=True, pickup_hours="Mon to Sat, 10am to 6pm"))).json()
    blr = next(w for w in whs if w["code"] == "BLR1")
    assert blr["pickup_enabled"] is True and blr["pickup_hours"] == "Mon to Sat, 10am to 6pm"
    assert next(w for w in (await tn.get("/api/seller/warehouses")).json() if w["code"] == "BLR1")["pickup_enabled"] is True

    assert (await tn.put(f"/api/seller/warehouses/{blr['id']}", _wh(pickup_hours="x" * 121))).status_code == 422
    whs = (await tn.put(f"/api/seller/warehouses/{blr['id']}", _wh())).json()
    assert next(w for w in whs if w["code"] == "BLR1")["pickup_enabled"] is False

    on = await admin.put("/api/admin/growth/settings", {"store_pickup": {"enabled": True}})
    assert on.status_code == 200 and (await admin.get("/api/admin/growth/settings")).json()["settings"]["store_pickup"]["enabled"] is True
