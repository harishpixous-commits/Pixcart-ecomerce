"""A seller double-clicking register or a document upload never gets a server error or a duplicate row."""
from __future__ import annotations

import asyncio

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import Seller, SellerDocument
from tests.conftest import PDF, login_phone


async def test_registering_and_uploading_twice_at_once_gives_one_seller_and_one_document(client, admin):
    u = await login_phone(client, "9770001101", name="Double Click")
    res = await asyncio.gather(*[u.post("/api/seller/register", {"display_name": "Double Click Store"}) for _ in range(5)])
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    assert any(x.status_code == 201 for x in res)
    async with SessionLocal() as s:
        assert (await s.execute(select(func.count()).select_from(Seller).where(Seller.display_name == "Double Click Store"))).scalar_one() == 1
        sid = (await s.execute(select(Seller.id).where(Seller.display_name == "Double Click Store"))).scalar_one()
    ups = await asyncio.gather(*[client.post("/api/seller/documents/pan_card", headers=u.h(), files={"file": ("p.pdf", PDF, "application/pdf")}) for _ in range(5)])
    assert all(x.status_code < 500 for x in ups), [(x.status_code, x.text[:150]) for x in ups]
    async with SessionLocal() as s:
        n = (await s.execute(select(func.count()).select_from(SellerDocument).where(SellerDocument.seller_id == sid, SellerDocument.kind == "pan_card"))).scalar_one()
    assert n == 1
