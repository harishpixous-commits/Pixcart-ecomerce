"""Refund execution: a pending refund on a payment whose provider has no gateway adapter (for example a 'cod'
payment, which live flows never refund but bad data can produce) must follow the designed failure path - attempts
count up, the error is recorded, and after 8 tries the refund is marked failed for the admin panel - instead of
crashing out of process_refund with an unhandled KeyError and being retried forever with attempts stuck at 0."""
from __future__ import annotations

import uuid

from sqlalchemy import select, update

from app.db import SessionLocal
from app.models import Payment, Refund
from app.services import orders as orders_svc
from tests.conftest import add_address, login_phone
from tests.test_phase2_money import setup
from tests.test_order_money import _paid_order


async def test_unknown_gateway_provider_fails_after_8_attempts(client, admin, categories, gateway):
    _tn, _ka, shirt, _phone = await setup(client, admin, categories)
    buyer = await login_phone(client, "9600000967", name="Refund Edge")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    o = await _paid_order(client, gateway, buyer, addr)
    # bad data shape: the payment's provider has no gateway adapter (live flows never refund cod). Flipped before the
    # cancel so the background refund task hits the same path whether or not the harness runs it inline.
    async with SessionLocal() as s:
        await s.execute(update(Payment).where(Payment.order_id == uuid.UUID(o["id"])).values(provider="cod"))
        await s.commit()
    sub = o["sub_orders"][0]
    await buyer.post(f"/api/orders/{o['id']}/cancel", {"reason": "Changed my mind", "sub_order_id": sub["id"]})
    async with SessionLocal() as s:
        rid = (await s.execute(select(Refund.id).where(Refund.order_id == uuid.UUID(o["id"])))).scalar_one()
        assert rid in await orders_svc.pending_refund_ids(s)
        seen = (await s.get(Refund, rid)).attempts  # 0 or 1, depending on whether the background task already ran
    while True:
        async with SessionLocal() as s:
            await orders_svc.process_refund(s, rid)
        async with SessionLocal() as s:
            refund = await s.get(Refund, rid)
            seen += 1
            assert refund.attempts == seen, f"attempt {seen} was rolled back"
            assert refund.last_error, "the gateway error must be recorded"
            assert refund.status == ("failed" if seen >= 8 else "pending")
            if seen >= 8:
                break
    async with SessionLocal() as s:
        assert rid not in await orders_svc.pending_refund_ids(s)
        await orders_svc.process_refund(s, rid)  # a retry after failed is a no-op
        refund = await s.get(Refund, rid)
        assert refund.status == "failed" and refund.attempts == 8
