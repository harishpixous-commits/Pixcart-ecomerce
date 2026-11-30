"""Store pickup hardening: handover code throttle, double taps, a mixed pickup and delivery cart, a prepaid pickup that is never collected."""
from __future__ import annotations

import asyncio
from datetime import timedelta

from sqlalchemy import select, update

from app.db import SessionLocal, utcnow
from app.jobs import refunds_job
from app.models import Refund, SubOrder
from app.services.pickup import cancel_uncollected
from tests.test_phase2_money import key
from tests.test_store_pickup_handover import _pickup_order
from tests.test_store_pickup_order import _ready


async def _ready_and_code(tn, buyer, order_id, sub):
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    assert (await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")).status_code == 200
    return (await buyer.get(f"/api/orders/{order_id}")).json()["sub_orders"][0]["pickup"]["code"]


async def test_wrong_handover_codes_are_throttled_and_even_the_right_code_waits(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    code = await _ready_and_code(tn, buyer, order_id, sub)
    wrong = "000000" if code != "000000" else "111111"
    for _ in range(6):
        r = await tn.post(f"/api/seller/orders/{sub}/handover", {"code": wrong})
        assert r.status_code == 400 and "wrong_code" in r.text
    r = await tn.post(f"/api/seller/orders/{sub}/handover", {"code": code})
    assert r.status_code == 429 and "rate_limited" in r.text
    assert (await tn.get(f"/api/seller/orders/{sub}")).json()["status"] == "packed"


async def test_double_taps_on_ready_and_handover_give_one_code_and_one_delivery(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    res = await asyncio.gather(*[tn.post(f"/api/seller/orders/{sub}/ready-for-pickup") for _ in range(4)])
    assert sorted(r.status_code for r in res) == [200, 400, 400, 400], [r.text for r in res]
    code = (await buyer.get(f"/api/orders/{order_id}")).json()["sub_orders"][0]["pickup"]["code"]
    res = await asyncio.gather(*[tn.post(f"/api/seller/orders/{sub}/handover", {"code": code}) for _ in range(4)])
    assert sorted(r.status_code for r in res) == [200, 400, 400, 400], [r.text for r in res]
    assert (await tn.get(f"/api/seller/orders/{sub}")).json()["status"] == "delivered"


async def test_handover_and_the_hold_sweep_at_once_end_in_one_state(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    code = await _ready_and_code(tn, buyer, order_id, sub)
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).where(SubOrder.id == sub).values(ready_for_pickup_at=utcnow() - timedelta(days=9)))
        await s.commit()

    async def sweep():
        async with SessionLocal() as s:
            return await cancel_uncollected(s)

    h, n = await asyncio.gather(tn.post(f"/api/seller/orders/{sub}/handover", {"code": code}), sweep())
    state = (await tn.get(f"/api/seller/orders/{sub}")).json()["status"]
    assert state in ("delivered", "cancelled")
    assert (h.status_code == 200) == (state == "delivered") and n == (1 if state == "cancelled" else 0), (h.status_code, h.text, n, state)


async def test_a_cart_with_one_pickup_package_and_one_delivered_package_keeps_them_apart(client, admin, categories):
    tn, shirt, sv, blr, main, buyer, addr = await _ready(client, admin, categories)
    await admin.put("/api/admin/growth/settings", {"store_pickup": {"enabled": True}})
    # a second seller's product in the same cart: delivered as usual
    from tests.conftest import make_live_product, make_seller

    ka = await make_seller(client, admin, "9400000077", name="Hubli Hub", pan="HUBLI1234H", state="29", city="Hubli", pincode="580001")
    phone = await make_live_product(client, admin, ka, categories["mobiles"], title="Hubli Phone Dual SIM", gst_bps=1800,
                                    variants=[{"sku": "HP-1", "options": {}, "mrp_paise": 150000, "price_paise": 120000, "stock": 10}])
    await buyer.post("/api/cart/items", {"variant_id": phone["variants"][0]["id"], "qty": 1})
    base = {"address_id": addr, "payment_method": "cod"}
    opts = (await buyer.get("/api/checkout/pickup-options")).json()["packages"]
    mine = next(p for p in opts if p["can_pick_up"])
    pick = {mine["seller_id"]: blr["id"]}
    q = (await buyer.post("/api/checkout/quote", {**base, "pickup": pick})).json()
    plain = (await buyer.post("/api/checkout/quote", base)).json()
    plain_fees = [g["shipping_fee"] for g in plain["groups"]]
    pick_fees = [g["shipping_fee"] for g in q["groups"]]
    assert len(pick_fees) == 2 and pick_fees.count(0) >= 1
    # exactly one package changed (the pickup one, now 0); the other keeps the fee it had
    assert sum(1 for a, b in zip(plain_fees, pick_fees) if a != b) <= 1
    assert plain["summary"]["grand_total"] - q["summary"]["grand_total"] == sum(plain_fees) - sum(pick_fees)
    r = await buyer.post("/api/orders", {**base, "idempotency_key": key(), "pickup": pick, "expected_total": q["summary"]["grand_total"]})
    assert r.status_code == 201, r.text
    subs = {s["id"]: s for s in r.json()["order"]["sub_orders"]}
    assert len(subs) == 2 and sorted(bool(s["is_pickup"]) for s in subs.values()) == [False, True]
    pk_id = next(i for i, s in subs.items() if s["is_pickup"])
    dl_id = next(i for i, s in subs.items() if not s["is_pickup"])
    # the delivered package follows the courier path and cannot use the pickup handover; the pickup package cannot ship
    await ka.post(f"/api/seller/orders/{dl_id}/confirm")
    assert (await ka.post(f"/api/seller/orders/{dl_id}/handover", {"code": "123456"})).status_code == 400
    await tn.post(f"/api/seller/orders/{pk_id}/confirm")
    assert "pickup_order" in (await tn.post(f"/api/seller/orders/{pk_id}/ship", {"courier_name": "DTDC", "tracking_number": "ABC1234"})).text
    # the hold sweep touches only the pickup package
    assert (await tn.post(f"/api/seller/orders/{pk_id}/ready-for-pickup")).status_code == 200
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).values(ready_for_pickup_at=utcnow() - timedelta(days=9), ).where(SubOrder.id == pk_id))
        await s.commit()
        assert await cancel_uncollected(s) == 1
    assert (await tn.get(f"/api/seller/orders/{pk_id}")).json()["status"] == "cancelled"
    assert (await ka.get(f"/api/seller/orders/{dl_id}")).json()["status"] == "confirmed"


async def test_a_prepaid_pickup_never_collected_is_cancelled_and_refunded_once(client, admin, categories, gateway):
    tn, shirt, sv, blr, main, buyer, addr = await _ready(client, admin, categories)
    await admin.put("/api/admin/growth/settings", {"store_pickup": {"enabled": True}})
    base = {"address_id": addr, "payment_method": "online"}
    opts = (await buyer.get("/api/checkout/pickup-options")).json()["packages"][0]
    pick = {opts["seller_id"]: blr["id"]}
    q = (await buyer.post("/api/checkout/quote", {**base, "pickup": pick})).json()
    r = (await buyer.post("/api/orders", {**base, "idempotency_key": key(), "pickup": pick, "expected_total": q["summary"]["grand_total"]})).json()
    pay = r["payment"]
    pid, sig = gateway.pay(pay["razorpay_order_id"])
    await buyer.post("/api/payments/razorpay/verify", {"razorpay_order_id": pay["razorpay_order_id"], "razorpay_payment_id": pid, "razorpay_signature": sig})
    sub = r["order"]["sub_orders"][0]["id"]
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).where(SubOrder.id == sub).values(ready_for_pickup_at=utcnow() - timedelta(days=9)))
        await s.commit()
    for _ in range(2):
        async with SessionLocal() as s:
            await cancel_uncollected(s)
    await refunds_job()
    async with SessionLocal() as s:
        refunds = list((await s.execute(select(Refund))).scalars())
    assert len(refunds) == 1 and refunds[0].amount_paise == q["summary"]["grand_total"], [(x.amount_paise, x.status) for x in refunds]
    assert len(gateway.refunds) == 1
