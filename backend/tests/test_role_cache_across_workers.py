"""A role saved on one server process applies on the others at once (it used to wait for a 10 second timer)."""
from __future__ import annotations

from sqlalchemy import update

from app.config import settings
from app.core import permissions
from app.db import SessionLocal, utcnow
from app.models import AdminRole


async def test_a_role_change_made_elsewhere_is_seen_without_waiting(admin, monkeypatch):
    monkeypatch.setattr(settings, "environment", "production")  # the cache is bypassed only in tests
    r = await admin.post("/api/admin/roles", {"name": "Cache probe", "permissions": ["orders"]})
    assert r.status_code == 201
    code = r.json()["code"]
    async with SessionLocal() as s:
        assert "orders" in (await permissions.load_roles(s))[code]
        assert "support" not in (await permissions.load_roles(s))[code]  # now cached
    # another process edits the role: this process is not told (no invalidate call)
    async with SessionLocal() as s:
        await s.execute(update(AdminRole).where(AdminRole.code == code).values(permissions=["dashboard", "orders", "support"], updated_at=utcnow()))
        await s.commit()
    async with SessionLocal() as s:
        assert "support" in (await permissions.load_roles(s))[code]
