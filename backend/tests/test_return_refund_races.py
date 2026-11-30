"""Several returns of the same units, asked for at the same moment, never refund more than was bought."""
from __future__ import annotations

import asyncio

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import Order, ReturnRequest
from tests.test_returns_policy import delivered_order, returnable


async def test_the_same_units_returned_by_several_requests_at_once_are_refunded_once(client, admin, categories):
    tn, buyer, o, sub_id, *_ = await delivered_order(client, admin, categories, qty=2, phone="9500000191")
    item = (await returnable(buyer, o["id"], sub_id))[0]
    body = {"sub_order_id": sub_id, "reason": "size_fit", "refund_upi": "priya@okaxis", "items": [{"order_item_id": item["order_item_id"], "qty": 2}]}
    res = await asyncio.gather(*[buyer.post("/api/returns", body) for _ in range(6)])
    assert all(r.status_code < 500 for r in res), [(r.status_code, r.text[:120]) for r in res]
    assert sorted(r.status_code for r in res).count(201) == 1, [r.status_code for r in res]
    async with SessionLocal() as s:
        n = (await s.execute(select(func.count()).select_from(ReturnRequest).where(ReturnRequest.sub_order_id == __import__("uuid").UUID(sub_id)))).scalar_one()
    assert n == 1


async def test_two_staff_receiving_the_same_return_at_once_refund_it_once(client, admin, categories):
    tn, buyer, o, sub_id, *_ = await delivered_order(client, admin, categories, qty=1, phone="9500000192")
    item = (await returnable(buyer, o["id"], sub_id))[0]
    r = await buyer.post("/api/returns", {"sub_order_id": sub_id, "reason": "size_fit", "refund_upi": "priya@okaxis", "items": [{"order_item_id": item["order_item_id"], "qty": 1}]})
    rid = r.json()["id"]
    await tn.post(f"/api/seller/returns/{rid}", {"action": "approve"})
    res = await asyncio.gather(tn.post(f"/api/seller/returns/{rid}", {"action": "received"}), admin.post(f"/api/admin/returns/{rid}", {"action": "received"}),
                               tn.post(f"/api/seller/returns/{rid}", {"action": "received"}))
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:120]) for x in res]
    async with SessionLocal() as s:
        order = (await s.execute(select(Order).where(Order.id == __import__("uuid").UUID(o["id"])))).scalar_one()
    assert order.refunded_total == item["unit_refund"], (order.refunded_total, item["unit_refund"])
