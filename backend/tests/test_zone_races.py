"""Two delivery zones can never claim the same pincode, even when created at the same moment."""
from __future__ import annotations

import asyncio

from sqlalchemy import select

from app.db import SessionLocal
from app.models import DeliveryZone


async def test_zones_created_at_once_with_the_same_pincode_give_one_zone(client, admin):
    calls = [admin.post("/api/admin/delivery/zones", {"name": f"Racer {i}", "city": "Salem", "pincodes": ["636001", "636002"], "is_active": True}) for i in range(5)]
    res = await asyncio.gather(*calls)
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    assert sum(x.status_code == 201 for x in res) == 1, [x.status_code for x in res]
    async with SessionLocal() as s:
        zones = (await s.execute(select(DeliveryZone).where(DeliveryZone.city == "Salem"))).scalars().all()
    assert len(zones) == 1


async def test_two_zones_edited_to_the_same_pincode_at_once_keep_pincodes_unique(client, admin):
    a = (await admin.post("/api/admin/delivery/zones", {"name": "Edit A", "city": "Erode", "pincodes": ["638001"], "is_active": True})).json()["id"]
    b = (await admin.post("/api/admin/delivery/zones", {"name": "Edit B", "city": "Erode", "pincodes": ["638002"], "is_active": True})).json()["id"]
    res = await asyncio.gather(*[admin.put(f"/api/admin/delivery/zones/{z}", {"name": n, "city": "Erode", "pincodes": ["638009"], "is_active": True}) for z, n in ((a, "Edit A"), (b, "Edit B"))])
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    assert sum(x.status_code == 200 for x in res) == 1, [x.status_code for x in res]
