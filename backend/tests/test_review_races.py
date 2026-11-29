"""Staff moderating the same review many times at once, with the customer deleting it, never fails and never pays the review bonus twice."""
from __future__ import annotations

import asyncio

from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key, setup, ship_and_deliver


async def test_publish_hide_and_delete_of_one_review_at_once_pay_the_bonus_at_most_once(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    assert (await admin.put("/api/admin/growth/settings", {"loyalty": {"enabled": True, "review_points": 50, "review_min_chars": 5}})).status_code == 200
    buyer = await login_phone(client, "9770000151", name="Review Racer")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    o = (await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})).json()["order"]
    await ship_and_deliver(tn, o["sub_orders"][0]["id"])
    r = await buyer.put(f"/api/catalog/products/{shirt['slug']}/reviews", {"rating": 5, "title": "Good", "body": "Lovely fabric and fit"})
    assert r.status_code in (200, 201), r.text
    listing = (await admin.get("/api/admin/reviews")).json()
    rows = listing.get("items") or listing.get("reviews") or listing
    rid = rows[0]["id"]
    await admin.post(f"/api/admin/reviews/{rid}/hide")
    res = await asyncio.gather(
        *[admin.post(f"/api/admin/reviews/{rid}/publish") for _ in range(4)],
        *[admin.post(f"/api/admin/reviews/{rid}/hide") for _ in range(2)],
        buyer.delete(f"/api/catalog/products/{shirt['slug']}/reviews"),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    from sqlalchemy import select

    from app.db import SessionLocal
    from app.models import LoyaltyEntry

    async with SessionLocal() as s:
        entries = (await s.execute(select(LoyaltyEntry).where(LoyaltyEntry.kind == "adjust", LoyaltyEntry.note.like("Review bonus%")))).scalars().all()
    assert len(entries) <= 1, [(e.kind, e.points) for e in entries]
