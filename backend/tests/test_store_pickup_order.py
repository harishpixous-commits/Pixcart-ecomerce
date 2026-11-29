"""Store pickup step 2b: a package chosen for pickup is placed with no delivery fee, no interstate tax, and stock from that warehouse."""
from __future__ import annotations

import uuid

from sqlalchemy import select

from app.db import SessionLocal
from app.models import InventoryLevel, SubOrder
from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key, setup
from tests.test_store_pickup_setup import _wh


async def _ready(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    sv = shirt["variants"][0]["id"]
    whs = (await tn.post("/api/seller/warehouses", _wh(pickup_enabled=True, pickup_hours="10 to 6"))).json()
    blr = next(w for w in whs if w["code"] == "BLR1")
    main = next(w for w in whs if w["is_default"])
    await tn.post("/api/seller/inventory/transfer", {"variant_id": sv, "from_warehouse_id": main["id"], "to_warehouse_id": blr["id"], "quantity": 3})
    buyer = await login_phone(client, "9876543902", name="Pickup Orderer")
    addr = await add_address(buyer, state="33", city="Coimbatore", pincode="641001")  # Tamil Nadu buyer, Karnataka warehouse
    await buyer.post("/api/cart/items", {"variant_id": sv, "qty": 1})
    return tn, shirt, sv, blr, main, buyer, addr


async def test_pickup_quote_and_order_have_no_delivery_fee_no_igst_and_take_stock_from_the_chosen_warehouse(client, admin, categories):
    tn, shirt, sv, blr, main, buyer, addr = await _ready(client, admin, categories)
    await admin.put("/api/admin/growth/settings", {"store_pickup": {"enabled": True}})
    base = {"address_id": addr, "payment_method": "cod"}
    plain = (await buyer.post("/api/checkout/quote", base)).json()
    opts = (await buyer.get("/api/checkout/pickup-options")).json()["packages"][0]
    pick = {opts["seller_id"]: blr["id"]}
    q = (await buyer.post("/api/checkout/quote", {**base, "pickup": pick})).json()
    assert q["groups"][0]["shipping_fee"] == 0
    assert plain["summary"]["grand_total"] - q["summary"]["grand_total"] == plain["groups"][0]["shipping_fee"]

    r = await buyer.post("/api/orders", {**base, "idempotency_key": key(), "pickup": pick, "expected_total": q["summary"]["grand_total"]})
    assert r.status_code == 201, r.text
    order = r.json()["order"]
    assert order["shipping_total"] == 0
    async with SessionLocal() as s:
        sub = (await s.execute(select(SubOrder).where(SubOrder.number == order["sub_orders"][0]["number"]))).scalar_one()
        assert sub.is_pickup is True and sub.is_interstate is False and sub.shipping_fee == 0 and sub.warehouse_id == uuid.UUID(blr["id"])
        assert (await s.get(InventoryLevel, (uuid.UUID(sv), uuid.UUID(blr["id"])))).quantity == 2
        assert (await s.get(InventoryLevel, (uuid.UUID(sv), uuid.UUID(main["id"])))).quantity == 7


async def test_pickup_is_refused_when_off_or_the_point_does_not_qualify(client, admin, categories):
    tn, shirt, sv, blr, main, buyer, addr = await _ready(client, admin, categories)
    base = {"address_id": addr, "payment_method": "cod"}
    seller = (await buyer.get("/api/cart")).json()["groups"][0]["seller"]["id"]
    off = await buyer.post("/api/checkout/quote", {**base, "pickup": {seller: blr["id"]}})
    assert off.status_code == 400 and "pickup_off" in off.text
    await admin.put("/api/admin/growth/settings", {"store_pickup": {"enabled": True}})
    assert (await buyer.post("/api/checkout/quote", {**base, "pickup": {seller: main["id"]}})).status_code == 400  # main warehouse did not allow pickup
    await buyer.post("/api/cart/items", {"variant_id": sv, "qty": 4})  # 5 in the cart, only 3 at the pickup point
    r = await buyer.post("/api/orders", {**base, "idempotency_key": key(), "pickup": {seller: blr["id"]}})
    assert r.status_code == 400
    async with SessionLocal() as s:
        assert (await s.get(InventoryLevel, (uuid.UUID(sv), uuid.UUID(blr["id"])))).quantity == 3
