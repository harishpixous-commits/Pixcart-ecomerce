"""Placing the order is the second place a coupon code can be guessed (the quote is the first): wrong codes there count too."""
from __future__ import annotations

import uuid

from tests.conftest import add_address, login_phone
from tests.test_phase2_money import setup


async def test_wrong_coupon_codes_at_place_order_are_limited(client, admin, categories):
    tn, ka, shirt, phone_p = await setup(client, admin, categories)
    sv = shirt["variants"][0]
    assert (await admin.post("/api/admin/coupons", {"code": "REALCODE2", "kind": "flat", "value": 1000, "show_on_checkout": False})).status_code == 201
    a = await login_phone(client, "9770000552", name="Order Guesser")
    addr = await add_address(a, state="33")
    await a.post("/api/cart/items", {"variant_id": sv["id"], "qty": 1})
    place = lambda code: a.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": uuid.uuid4().hex, "coupon_code": code})
    for i in range(30):
        r = await place(f"WRONG{i:03d}")
        assert r.status_code == 400 and r.json()["error"]["code"] == "coupon_invalid", r.text
    blocked = await place("REALCODE2")
    assert blocked.status_code == 429, blocked.text   # the right code is refused too, for a while
    # without a typed code the order still goes through
    ok = await a.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": uuid.uuid4().hex})
    assert ok.status_code == 201, ok.text
