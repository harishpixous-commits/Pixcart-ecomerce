"""Creating the same role many times at once gives one role and no server error."""
from __future__ import annotations

import asyncio

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import AdminRole


async def test_same_role_created_five_times_at_once_gives_one_role(client, admin):
    res = await asyncio.gather(*[admin.post("/api/admin/roles", {"name": "Night desk", "permissions": ["orders"]}) for _ in range(5)])
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    assert sum(x.status_code == 201 for x in res) == 1, [x.status_code for x in res]
    async with SessionLocal() as s:
        n = (await s.execute(select(func.count()).select_from(AdminRole).where(func.lower(AdminRole.name) == "night desk"))).scalar_one()
    assert n == 1


async def test_renaming_two_roles_to_the_same_name_at_once_keeps_names_unique(client, admin):
    a = (await admin.post("/api/admin/roles", {"name": "Early desk", "permissions": ["orders"]})).json()["code"]
    b = (await admin.post("/api/admin/roles", {"name": "Late desk", "permissions": ["orders"]})).json()["code"]
    res = await asyncio.gather(*[admin.put(f"/api/admin/roles/{c}", {"name": "Shared desk", "permissions": ["orders"]}) for c in (a, b)])
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    assert sum(x.status_code == 200 for x in res) == 1, [x.status_code for x in res]
