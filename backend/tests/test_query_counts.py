"""N+1 guard: the number of SQL statements behind the main list screens must not grow with the number of rows."""
from __future__ import annotations

from sqlalchemy import event

from app.db import engine
from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key, setup

LISTS = [
    ("buyer", "/api/orders"),
    ("buyer", "/api/notifications"),
    ("seller", "/api/seller/orders"),
    ("seller", "/api/seller/dashboard"),
    ("admin", "/api/admin/orders"),
]


async def _count(who, url) -> int:
    n = 0

    def tick(*_a, **_k):
        nonlocal n
        n += 1

    sync = engine.sync_engine
    event.listen(sync, "before_cursor_execute", tick)
    try:
        r = await who.get(url)
        assert r.status_code == 200, (url, r.status_code, r.text[:200])
    finally:
        event.remove(sync, "before_cursor_execute", tick)
    return n


async def _place(buyer, addr, shirt, phone_p, n):
    for _ in range(n):
        for v in (shirt, phone_p):
            assert (await buyer.post("/api/cart/items", {"variant_id": v["variants"][0]["id"], "qty": 1})).status_code == 200
        r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})
        assert r.status_code == 201, r.text


async def test_list_screens_run_the_same_number_of_queries_for_3_and_12_orders(client, admin, categories):
    tn, ka, shirt, phone_p = await setup(client, admin, categories)
    buyer = await login_phone(client, "9770000501", "Query Counter")
    addr = await add_address(buyer, state="33")
    who = {"buyer": buyer, "seller": tn, "admin": admin}
    await _place(buyer, addr, shirt, phone_p, 3)
    small = {u: await _count(who[w], u) for w, u in LISTS}
    await _place(buyer, addr, shirt, phone_p, 5)
    big = {u: await _count(who[w], u) for w, u in LISTS}
    print("queries 3 orders", small, "8 orders", big)
    grew = {u: (small[u], big[u]) for u in small if big[u] > small[u]}
    assert not grew, f"statement count grows with rows (N+1): {grew}"
