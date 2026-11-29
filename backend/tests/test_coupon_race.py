"""A coupon with one use left cannot be used twice by two customers ordering at the same moment."""
from __future__ import annotations

import asyncio
import uuid

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import Coupon
from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key, setup


async def test_last_use_of_a_coupon_goes_to_one_order(client, admin, categories):
    tn, ka, shirt, phone_p = await setup(client, admin, categories)
    sv = shirt["variants"][0]
    assert (await admin.post("/api/admin/coupons", {"code": "ONLYONE", "kind": "flat", "value": 1000, "usage_limit": 1, "show_on_checkout": False})).status_code == 201
    buyers = [await login_phone(client, f"97700006{i:02d}", name=f"Racer {i}") for i in range(5)]
    addrs = [await add_address(b, state="33") for b in buyers]
    for b in buyers:
        assert (await b.post("/api/cart/items", {"variant_id": sv["id"], "qty": 1})).status_code == 200
    results = await asyncio.gather(*[
        b.post("/api/orders", {"address_id": a, "payment_method": "cod", "idempotency_key": key(), "coupon_code": "ONLYONE"})
        for b, a in zip(buyers, addrs, strict=True)
    ])
    won = [r for r in results if r.status_code == 201]
    assert len(won) == 1, [r.status_code for r in results]
    assert all(r.status_code in (400, 409) for r in results if r.status_code != 201), [r.status_code for r in results]
    async with SessionLocal() as s:
        c = (await s.execute(select(Coupon).where(Coupon.code == "ONLYONE"))).scalar_one()
        assert c.used_count == 1


async def test_one_cart_checked_out_many_times_at_once_makes_one_order(client, admin, categories):
    from app.models import Order
    tn, ka, shirt, phone_p = await setup(client, admin, categories)
    sv = shirt["variants"][0]
    buyer = await login_phone(client, "9770000699", name="Checkout Racer")
    addr = await add_address(buyer, state="33")
    assert (await buyer.post("/api/cart/items", {"variant_id": sv["id"], "qty": 1})).status_code == 200
    rs = await asyncio.gather(*[buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()}) for _ in range(6)])
    assert all(r.status_code < 500 for r in rs), [(r.status_code, r.text[:100]) for r in rs]
    assert sum(r.status_code == 201 for r in rs) == 1, [r.status_code for r in rs]
    async with SessionLocal() as s:
        n = (await s.execute(select(func.count()).select_from(Order).where(Order.user_id == uuid.UUID(str(buyer.user["id"]))))).scalar_one()
    assert n == 1


async def test_the_same_coupon_code_created_at_once_makes_one_coupon(client, admin, categories):
    rs = await asyncio.gather(*[admin.post("/api/admin/coupons", {"code": "RACE50", "kind": "flat", "value": 5000, "usage_limit": 10}) for _ in range(6)])
    assert all(r.status_code < 500 for r in rs), [(r.status_code, r.text[:100]) for r in rs]
    assert sum(r.status_code == 201 for r in rs) == 1, [r.status_code for r in rs]
    async with SessionLocal() as s:
        assert (await s.execute(select(func.count()).select_from(Coupon).where(Coupon.code == "RACE50"))).scalar_one() == 1


async def test_admin_settings_saved_many_times_at_once_never_give_a_server_error(client, admin, categories):
    calls = []
    for i in range(4):
        calls.append(admin.put("/api/admin/settings", {"admin_layout_default": "rail" if i % 2 else "glass"}))
        calls.append(admin.put("/api/admin/growth/settings", {"referral": {"enabled": bool(i % 2), "min_order_paise": 100 + i}}))
        calls.append(admin.put("/api/admin/review-settings", {"photos": bool(i % 2)}))
    rs = await asyncio.gather(*calls)
    assert all(r.status_code < 500 for r in rs), [(r.status_code, r.text[:100]) for r in rs if r.status_code >= 500]
