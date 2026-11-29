"""Store pickup step 3: ready for pickup, handover by code, no courier for a pickup package."""
from __future__ import annotations

from sqlalchemy import select

from app.db import SessionLocal
from app.models import SubOrder
from tests.test_phase2_money import key
from tests.test_store_pickup_order import _ready


async def _pickup_order(client, admin, categories):
    tn, shirt, sv, blr, main, buyer, addr = await _ready(client, admin, categories)
    await admin.put("/api/admin/growth/settings", {"store_pickup": {"enabled": True}})
    base = {"address_id": addr, "payment_method": "cod"}
    opts = (await buyer.get("/api/checkout/pickup-options")).json()["packages"][0]
    pick = {opts["seller_id"]: blr["id"]}
    q = (await buyer.post("/api/checkout/quote", {**base, "pickup": pick})).json()
    r = await buyer.post("/api/orders", {**base, "idempotency_key": key(), "pickup": pick, "expected_total": q["summary"]["grand_total"]})
    assert r.status_code == 201, r.text
    order = r.json()["order"]
    async with SessionLocal() as s:
        sub_id = str((await s.execute(select(SubOrder.id).where(SubOrder.number == order["sub_orders"][0]["number"]))).scalar_one())
    return tn, buyer, order["id"], sub_id


async def test_pickup_package_has_no_courier_and_is_handed_over_with_the_customers_code(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    assert (await tn.post(f"/api/seller/orders/{sub}/confirm")).status_code == 200
    # the customer sees where to collect, but no code before it is ready
    pk = (await buyer.get(f"/api/orders/{order_id}")).json()["sub_orders"][0]
    assert pk["is_pickup"] is True and pk["pickup"]["hours"] == "10 to 6" and pk["pickup"]["code"] == ""
    # no courier for a pickup package, at any step
    for path, body in (("ship", {"courier_name": "DTDC", "tracking_number": "ABC1234"}), ("deliver", None)):
        r = await tn.post(f"/api/seller/orders/{sub}/{path}", body) if body else await tn.post(f"/api/seller/orders/{sub}/{path}")
        assert r.status_code >= 400 and "pickup_order" in r.text, r.text
    # ready for pickup (confirmed -> packed is done for them) makes the code and the customer sees it
    r = await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")
    assert r.status_code == 200, r.text
    assert r.json()["status"] == "packed" and r.json()["is_pickup"] is True and r.json()["pickup_ready_at"]
    assert "delivery_otp" not in r.text  # the seller is not shown the code
    pk = (await buyer.get(f"/api/orders/{order_id}")).json()["sub_orders"][0]
    code = pk["pickup"]["code"]
    assert len(code) == 6 and code.isdigit()
    assert (await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")).status_code == 400  # not twice
    # a wrong code does nothing; the right one delivers it
    wrong = "000000" if code != "000000" else "111111"
    r = await tn.post(f"/api/seller/orders/{sub}/handover", {"code": wrong})
    assert r.status_code == 400 and "wrong_code" in r.text
    assert (await tn.get(f"/api/seller/orders/{sub}")).json()["status"] == "packed"
    r = await tn.post(f"/api/seller/orders/{sub}/handover", {"code": code})
    assert r.status_code == 200, r.text
    assert r.json()["status"] == "delivered" and r.json()["delivered_at"]
    pk = (await buyer.get(f"/api/orders/{order_id}")).json()["sub_orders"][0]
    assert pk["status"] == "delivered" and pk["pickup"]["code"] == ""
    assert (await tn.post(f"/api/seller/orders/{sub}/handover", {"code": code})).status_code == 400


async def test_handover_is_refused_before_the_package_is_ready(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    r = await tn.post(f"/api/seller/orders/{sub}/handover", {"code": "123456"})
    assert r.status_code == 400 and "not_ready" in r.text
