"""Store pickup: one "collect it soon" note per package, reminder_days before the hold ends (0 = off)."""
from __future__ import annotations

from datetime import timedelta

from sqlalchemy import func, select, update

from app.db import SessionLocal, utcnow
from app.models import SubOrder
from app.models.extended import Notification
from app.services.pickup import cancel_uncollected, remind_uncollected
from tests.test_store_pickup_handover import _pickup_order


async def _age(sub_id, days):
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).where(SubOrder.id == sub_id).values(ready_for_pickup_at=utcnow() - timedelta(days=days)))
        await s.commit()


async def _remind():
    async with SessionLocal() as s:
        return await remind_uncollected(s)


async def _notes(user_id):
    async with SessionLocal() as s:
        return (await s.execute(select(func.count()).select_from(Notification).where(Notification.user_id == user_id, Notification.event == "pickup_hold_reminder"))).scalar_one()


async def test_the_reminder_goes_out_once_in_the_last_day_and_not_before_or_after(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")
    async with SessionLocal() as s:
        from app.models import Order
        uid = (await s.execute(select(Order.user_id).where(Order.id == order_id))).scalar_one()
    await _age(sub, 3)
    assert await _remind() == 0                      # four days left (hold 7, lead 1): too early
    await _age(sub, 6.5)
    assert await _remind() == 1                      # inside the last day
    assert await _remind() == 0                      # never twice
    assert await _notes(uid) == 1


async def test_reminder_days_zero_switches_it_off_and_a_package_past_the_hold_gets_no_note(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")
    await _age(sub, 6.5)
    assert (await admin.put("/api/admin/growth/settings", {"store_pickup": {"reminder_days": 0}})).status_code == 200
    assert await _remind() == 0
    assert (await admin.put("/api/admin/growth/settings", {"store_pickup": {"reminder_days": 1}})).status_code == 200
    await _age(sub, 8)
    assert await _remind() == 0                      # already past the hold: the cancel sweep handles it
    async with SessionLocal() as s:
        assert await cancel_uncollected(s) == 1
