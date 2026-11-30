"""Store pickup: the seller extends the hold once; the clock, the reminder and the cancel sweep follow."""
from __future__ import annotations

from datetime import timedelta

from sqlalchemy import select, update

from app.db import SessionLocal, utcnow
from app.models import SubOrder
from app.services.pickup import cancel_uncollected, remind_uncollected
from tests.test_store_pickup_handover import _pickup_order


async def _age(sub_id, days):
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).where(SubOrder.id == sub_id).values(ready_for_pickup_at=utcnow() - timedelta(days=days)))
        await s.commit()


async def test_extend_gives_more_days_once_and_re_arms_the_reminder(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    assert (await tn.post(f"/api/seller/orders/{sub}/extend-pickup-hold", {"days": 3})).status_code == 400  # not ready yet
    await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")
    await _age(sub, 6.5)
    async with SessionLocal() as s:
        assert await remind_uncollected(s) == 1
    r = await tn.post(f"/api/seller/orders/{sub}/extend-pickup-hold", {"days": 3})
    assert r.status_code == 200 and r.json()["pickup_extended"] is True
    assert (await tn.post(f"/api/seller/orders/{sub}/extend-pickup-hold", {"days": 1})).json()["error"]["code"] == "already_extended"
    async with SessionLocal() as s:
        assert await cancel_uncollected(s) == 0
    async with SessionLocal() as s:
        assert await remind_uncollected(s) == 0       # the clock moved forward: 3.5 days into the hold, no note yet
    await _age(sub, 6.5)                              # near the end of the new hold: the note was re-armed, so it goes again
    async with SessionLocal() as s:
        assert await remind_uncollected(s) == 1


async def test_extend_rules_bad_days_past_hold_other_seller(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")
    assert (await tn.post(f"/api/seller/orders/{sub}/extend-pickup-hold", {"days": 0})).status_code == 422
    assert (await tn.post(f"/api/seller/orders/{sub}/extend-pickup-hold", {"days": 8})).json()["error"]["code"] == "bad_days"
    assert (await buyer.post(f"/api/seller/orders/{sub}/extend-pickup-hold", {"days": 2})).status_code in (403, 404)
    await _age(sub, 8)
    assert (await tn.post(f"/api/seller/orders/{sub}/extend-pickup-hold", {"days": 2})).json()["error"]["code"] == "hold_over"
    async with SessionLocal() as s:
        assert await cancel_uncollected(s) == 1
