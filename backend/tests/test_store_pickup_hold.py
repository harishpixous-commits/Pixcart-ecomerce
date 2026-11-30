"""Store pickup: a package waiting at the counter longer than the hold days is cancelled by the system."""
from __future__ import annotations

from datetime import timedelta

from sqlalchemy import select, update

from app.db import SessionLocal, utcnow
from app.models import InventoryLevel, SubOrder
from app.services.pickup import cancel_uncollected
from tests.test_store_pickup_handover import _pickup_order


async def _stock(sub_id):
    async with SessionLocal() as s:
        sub = await s.get(SubOrder, sub_id)
        return (await s.execute(select(InventoryLevel.quantity).where(InventoryLevel.warehouse_id == sub.warehouse_id))).scalar_one()


async def _age(sub_id, days):
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).where(SubOrder.id == sub_id).values(ready_for_pickup_at=utcnow() - timedelta(days=days)))
        await s.commit()


async def _sweep():
    async with SessionLocal() as s:
        return await cancel_uncollected(s)


async def test_a_pickup_package_not_collected_within_the_hold_days_is_cancelled_with_stock_back(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    assert (await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")).status_code == 200
    held = await _stock(sub)
    await _age(sub, 3)
    assert await _sweep() == 0  # default hold is 7 days
    await _age(sub, 8)
    assert await _sweep() == 1
    assert await _sweep() == 0  # never twice
    pk = (await buyer.get(f"/api/orders/{order_id}")).json()["sub_orders"][0]
    assert pk["status"] == "cancelled" and pk["cancelled_by"] == "system" and pk["pickup"]["code"] == ""
    assert await _stock(sub) == held + 1


async def test_a_package_not_ready_yet_is_never_cancelled_by_the_hold(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).where(SubOrder.id == sub).values(created_at=utcnow() - timedelta(days=30)))
        await s.commit()
    assert await _sweep() == 0
    assert (await tn.get(f"/api/seller/orders/{sub}")).json()["status"] == "confirmed"


async def test_the_hold_days_setting_decides_when_a_waiting_package_is_cancelled(client, admin, categories):
    tn, buyer, order_id, sub = await _pickup_order(client, admin, categories)
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    await tn.post(f"/api/seller/orders/{sub}/ready-for-pickup")
    await _age(sub, 3)
    assert await _sweep() == 0
    assert (await admin.put("/api/admin/growth/settings", {"store_pickup": {"hold_days": 2}})).status_code == 200
    assert await _sweep() == 1
    assert (await tn.get(f"/api/seller/orders/{sub}")).json()["status"] == "cancelled"
