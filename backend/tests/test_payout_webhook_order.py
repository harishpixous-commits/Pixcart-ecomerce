"""RazorpayX webhooks arrive out of order: a late "processed" must not pay a payout we already failed (its money went back to the seller's balance)."""
from __future__ import annotations

import uuid

from sqlalchemy import select

from app.db import SessionLocal
from app.models.extended import Payout
from app.services.ledger import apply_payout_webhook
from tests.test_phase2_money import setup


async def test_a_late_processed_event_does_not_pay_a_failed_payout(client, admin, categories):
    tn, *_ = await setup(client, admin, categories)
    async with SessionLocal() as s:
        s.add(Payout(number="PO-SYNTH-ORD", seller_id=uuid.UUID(tn.seller_id), amount=150000, status="processing", mode="razorpayx", provider_payout_id="pout_ord_1"))
        await s.commit()
    async with SessionLocal() as s:
        await apply_payout_webhook(s, "pout_ord_1", "failed", "", "Beneficiary bank is down")
        await s.commit()
    async with SessionLocal() as s:
        await apply_payout_webhook(s, "pout_ord_1", "processed", "UTRLATE", "")   # arrives after the failure
        await s.commit()
    async with SessionLocal() as s:
        p = (await s.execute(select(Payout).where(Payout.number == "PO-SYNTH-ORD"))).scalar_one()
        assert p.status == "failed" and p.utr == "" and p.paid_at is None
