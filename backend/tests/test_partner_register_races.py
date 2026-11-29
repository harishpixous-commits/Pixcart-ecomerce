"""A rider tapping Register several times at once gets one partner record and no server error."""
from __future__ import annotations

import asyncio

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import DeliveryBoy
from tests.conftest import login_phone


async def test_registering_as_a_partner_five_times_at_once_gives_one_partner(client, admin):
    r = await admin.put("/api/admin/delivery/settings", {"enabled": True, "registration_open": True})
    assert r.status_code == 200, r.text
    rider = await login_phone(client, "9770001301", name="Double Tap Rider")
    body = {"name": "Double Tap Rider", "city": "Coimbatore", "address": "12 Gandhi Road", "vehicle_type": "bike", "vehicle_no": "tn 38 ab 1234",
            "license_no": "TN38 20190012345", "id_proof_type": "aadhaar", "id_proof_no": "234567890123"}
    res = await asyncio.gather(*[rider.post("/api/delivery/register", body) for _ in range(5)])
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    assert sum(x.status_code == 201 for x in res) == 1, [x.status_code for x in res]
    async with SessionLocal() as s:
        n = (await s.execute(select(func.count()).select_from(DeliveryBoy).where(DeliveryBoy.phone == "9770001301"))).scalar_one()
    assert n == 1
