"""One payout marked paid, sent and cancelled at once never gives a server error and ends in one state with the seller's money accounted for."""
from __future__ import annotations

import asyncio
import uuid
from datetime import timedelta

from sqlalchemy import func, select

from app.db import SessionLocal, utcnow
from tests.test_phase2_money import setup


async def test_payout_paid_send_and_cancel_at_once_end_in_one_state(client, admin, categories):
    from app.models.extended import LedgerEntry, Payout

    tn, ka, shirt, phone = await setup(client, admin, categories)
    async with SessionLocal() as s:
        s.add(LedgerEntry(seller_id=uuid.UUID(tn.seller_id), kind="adjustment", amount=250000, description="Race", available_at=utcnow() - timedelta(days=1), created_at=utcnow()))
        await s.commit()
    assert (await admin.post("/api/admin/payouts/run")).status_code == 200
    async with SessionLocal() as s:
        pid = str((await s.execute(select(Payout.id).where(Payout.seller_id == uuid.UUID(tn.seller_id)))).scalar_one())
    res = await asyncio.gather(
        admin.post(f"/api/admin/payouts/{pid}/paid", {"utr": "UTR123456"}),
        admin.post(f"/api/admin/payouts/{pid}/paid", {"utr": "UTR123456"}),
        admin.post(f"/api/admin/payouts/{pid}/cancel"),
        admin.post(f"/api/admin/payouts/{pid}/cancel"),
        admin.post(f"/api/admin/payouts/{pid}/send"),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    async with SessionLocal() as s:
        p = (await s.execute(select(Payout).where(Payout.id == uuid.UUID(pid)))).scalar_one()
        assert p.status in ("paid", "cancelled", "processing", "sent"), p.status
        tied = (await s.execute(select(func.count()).select_from(LedgerEntry).where(LedgerEntry.payout_id == uuid.UUID(pid)))).scalar_one()
    if p.status == "cancelled":
        assert tied == 0, tied  # the money is free for the next run
    else:
        assert tied >= 1, tied
