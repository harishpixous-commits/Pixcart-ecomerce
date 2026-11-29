"""With thousands of rows the main admin lists and the shopper's own lists still answer fast (and never return everything)."""
from __future__ import annotations

import time
import uuid
from datetime import timedelta

from app.db import SessionLocal, utcnow
from app.models import AuditLog, User
from app.models.extended import Notification
from tests.conftest import login_phone


async def test_lists_stay_fast_with_thousands_of_rows(client, admin, categories):
    me = await login_phone(client, "9880000820", name="Big Data")
    now = utcnow()
    async with SessionLocal() as s:
        s.add_all([User(phone=f"7{n:09d}", name=f"Customer {n} Kumar", email=f"cust{n}@example.test") for n in range(4000)])
        s.add_all([AuditLog(action=f"thing.{n % 20}", entity_type="order", entity_id=str(uuid.uuid4()), detail="x" * 80, created_at=now - timedelta(seconds=n)) for n in range(6000)])
        await s.flush()
        uid = uuid.UUID(str(me.user["id"]))
        s.add_all([Notification(user_id=uid, event="order_placed", channel="inapp", subject=f"Note {n}", body="b" * 100, status="sent", created_at=now - timedelta(seconds=n)) for n in range(3000)])
        await s.commit()
    slow = []
    for path in ("/api/admin/customers", "/api/admin/customers?q=Customer+39", "/api/admin/customers?kind=customers&page=40",
                 "/api/admin/audit", "/api/admin/audit?page=100", "/api/admin/products", "/api/admin/orders", "/api/notifications"):
        client_ = me if path.startswith("/api/notifications") else admin
        t = time.perf_counter()
        r = await client_.get(path)
        dt = time.perf_counter() - t
        assert r.status_code == 200, (path, r.status_code, r.text[:150])
        print(f"TIMING {path} {dt:.2f}s {len(r.content)} bytes")
        if dt > 1.0:
            slow.append((path, round(dt, 2)))
        assert len(r.content) < 400_000, (path, len(r.content))
    assert not slow, slow
