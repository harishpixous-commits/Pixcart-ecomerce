"""The customer's verify call and several webhooks for the same payment arriving together pay the order once."""
from __future__ import annotations

import asyncio
import hashlib
import hmac
import json
import uuid

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import OrderEvent
from tests.conftest import add_address, login_phone
from tests.test_orders import marketplace
from tests.test_phase2_money import key


async def test_verify_and_webhooks_at_once_pay_the_order_once(client, admin, categories, gateway):
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    buyer = await login_phone(client, "9300000903")
    addr = await add_address(buyer, state="29", city="Bengaluru", pincode="560034")
    await buyer.post("/api/cart/items", {"variant_id": cable["variants"][0]["id"], "qty": 2})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "online", "idempotency_key": key()})
    assert r.status_code == 201, r.text
    order, pay = r.json()["order"], r.json()["payment"]
    pid, sig = gateway.pay(pay["razorpay_order_id"])
    event = {"event": "payment.captured", "created_at": 1, "payload": {"payment": {"entity": gateway.payments[pid]}}}
    raw = json.dumps(event).encode()
    wsig = hmac.new(b"whsec_test", raw, hashlib.sha256).hexdigest()

    def hook(i: int):
        return client.post("/api/payments/razorpay/webhook", content=raw, headers={"X-Razorpay-Signature": wsig, "X-Razorpay-Event-Id": f"evt_race_{i}", "Content-Type": "application/json"})

    calls = [buyer.post("/api/payments/razorpay/verify", {"razorpay_order_id": pay["razorpay_order_id"], "razorpay_payment_id": pid, "razorpay_signature": sig}) for _ in range(2)]
    calls += [hook(i) for i in range(3)]
    res = await asyncio.gather(*calls)
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    detail = (await buyer.get(f"/api/orders/{order['id']}")).json()
    assert detail["payment_status"] == "paid" and all(s["status"] == "placed" for s in detail["sub_orders"])
    async with SessionLocal() as s:
        paid_events = (await s.execute(select(func.count()).select_from(OrderEvent).where(OrderEvent.order_id == uuid.UUID(order["id"]), OrderEvent.to_status == "placed"))).scalar_one()
    assert paid_events == len(detail["sub_orders"]), paid_events
