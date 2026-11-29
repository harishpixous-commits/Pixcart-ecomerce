"""Redeeming one gift card many times at once, while staff void it, never gives out more than the balance."""
from __future__ import annotations

import asyncio

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import GiftCard, GiftCardUse
from tests.conftest import login_phone


async def test_many_redeems_and_a_void_at_once_never_exceed_the_balance(client, admin):
    assert (await admin.put("/api/admin/growth/settings", {"gift_cards": {"enabled": True, "min_paise": 10000, "max_paise": 100000}})).status_code == 200
    card = (await admin.post("/api/admin/growth/gift-cards", {"amount_paise": 20000})).json()["items"][0]
    code = card["code"]
    buyers = [await login_phone(client, f"97700009{i:02d}", name=f"Gift {i}") for i in range(6)]
    calls = [b.post("/api/gift-cards/redeem", {"code": code, "amount_paise": 5000}) for b in buyers]
    calls += [admin.post(f"/api/admin/growth/gift-cards/{card['id']}/void", {})]
    res = await asyncio.gather(*calls)
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    ok = sum(x.status_code == 200 for x in res[:6])
    assert ok <= 4
    async with SessionLocal() as s:
        used = (await s.execute(select(func.coalesce(func.sum(GiftCardUse.amount_paise), 0)))).scalar_one()
        bal = (await s.execute(select(GiftCard.balance_paise).where(GiftCard.code == code))).scalar_one()
    assert used == ok * 5000 and bal == 20000 - used and bal >= 0
