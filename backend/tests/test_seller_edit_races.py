"""A seller changing price, stock or availability while shoppers check out never gives a server error or a negative stock."""
from __future__ import annotations

import asyncio
import uuid

from app.db import SessionLocal
from app.models import Variant
from tests.conftest import login_phone
from tests.test_orders import add_address, key, marketplace


async def test_seller_edits_while_shoppers_order(client, admin, categories):
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    vid = cable["variants"][0]["id"]
    buyers = [await login_phone(client, f"93200000{i:02d}") for i in range(8)]
    addrs = [await add_address(b, state="29") for b in buyers]
    for b in buyers:
        assert (await b.post("/api/cart/items", {"variant_id": vid, "qty": 2})).status_code == 200
    edits = [
        ka.patch(f"/api/seller/variants/{vid}", {"price_paise": 25000 + 100 * i, "stock": 12 - i})
        for i in range(6)
    ] + [ka.patch(f"/api/seller/variants/{vid}", {"is_active": False}), ka.patch(f"/api/seller/variants/{vid}", {"is_active": True})]
    orders = [b.post("/api/orders", {"address_id": a, "payment_method": "cod", "idempotency_key": key()}) for b, a in zip(buyers, addrs, strict=True)]
    results = await asyncio.gather(*edits, *orders)
    bad = [(r.status_code, r.text[:160]) for r in results if r.status_code >= 500]
    assert not bad, bad
    async with SessionLocal() as s:
        v = await s.get(Variant, uuid.UUID(vid))
        assert v.stock >= 0
