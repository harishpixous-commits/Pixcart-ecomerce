"""Staff editing a coupon while customers order with it never gives a server error and never loses a use."""
from __future__ import annotations

import asyncio

from sqlalchemy import select

from app.db import SessionLocal
from app.models import Coupon, Order
from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key, setup


async def test_coupon_edits_while_customers_order_never_fail_and_count_every_use(client, admin, categories):
    tn, ka, shirt, phone_p = await setup(client, admin, categories)
    sv = shirt["variants"][0]
    r = await admin.post("/api/admin/coupons", {"code": "EDITME", "kind": "flat", "value": 1000, "usage_limit": 50, "show_on_checkout": False})
    assert r.status_code == 201, r.text
    cid = r.json()["id"]
    buyers = [await login_phone(client, f"97700007{i:02d}", name=f"Editor {i}") for i in range(4)]
    addrs = [await add_address(b, state="33") for b in buyers]
    for b in buyers:
        assert (await b.post("/api/cart/items", {"variant_id": sv["id"], "qty": 1})).status_code == 200
    calls = [b.post("/api/orders", {"address_id": a, "payment_method": "cod", "idempotency_key": key(), "coupon_code": "EDITME"}) for b, a in zip(buyers, addrs, strict=True)]
    calls += [admin.put(f"/api/admin/coupons/{cid}", {"code": "EDITME", "kind": "flat", "value": 500 + i * 100, "usage_limit": 50 - i, "show_on_checkout": False}) for i in range(4)]
    res = await asyncio.gather(*calls)
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    assert [x.status_code for x in res[4:]].count(200) >= 1, [(x.status_code, x.text[:120]) for x in res[4:]]
    won = sum(x.status_code == 201 for x in res[:4])
    async with SessionLocal() as s:
        c = (await s.execute(select(Coupon).where(Coupon.code == "EDITME"))).scalar_one()
    assert c.used_count == won, (c.used_count, won)
