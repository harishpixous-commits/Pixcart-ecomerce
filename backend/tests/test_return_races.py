"""A return approved, rejected, cancelled and received at the same moment never fails and ends in one state."""
from __future__ import annotations

import asyncio
import uuid

from sqlalchemy import select

from app.db import SessionLocal
from tests.test_orders import marketplace
from tests.test_phase2_money import ship_and_deliver
from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key


async def test_return_approve_reject_cancel_and_receive_at_once_end_in_one_state(client, admin, categories):
    from app.models import ReturnRequest

    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    buyer = await login_phone(client, "9300000177")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    o = (await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})).json()["order"]
    sid = o["sub_orders"][0]["id"]
    await ship_and_deliver(tn, sid)
    item_id = (await buyer.get(f"/api/orders/{o['id']}/returnable")).json()["items"][sid][0]["order_item_id"]
    r = await buyer.post("/api/returns", {"sub_order_id": sid, "items": [{"order_item_id": item_id, "qty": 1}], "reason": "size_fit", "refund_upi": "priya@okaxis"})
    assert r.status_code == 201, r.text
    rid = r.json()["id"]
    res = await asyncio.gather(
        tn.post(f"/api/seller/returns/{rid}", {"action": "approve"}),
        tn.post(f"/api/seller/returns/{rid}", {"action": "approve"}),
        tn.post(f"/api/seller/returns/{rid}", {"action": "reject", "note": "Used item"}),
        buyer.post(f"/api/returns/{rid}/cancel"),
        tn.post(f"/api/seller/returns/{rid}", {"action": "received"}),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    async with SessionLocal() as s:
        ret = (await s.execute(select(ReturnRequest).where(ReturnRequest.id == uuid.UUID(rid)))).scalar_one()
    assert ret.status in ("approved", "rejected", "cancelled", "received", "refunded", "requested"), ret.status
    if ret.status in ("rejected", "cancelled"):
        assert not getattr(ret, "credit_note_number", None)
