"""Customer replies, staff replies, closing and rating one ticket at once never give a server error and end in one consistent state."""
from __future__ import annotations

import asyncio

from tests.conftest import login_phone


async def test_ticket_replies_close_and_rating_at_once_never_fail(client, admin):
    buyer = await login_phone(client, "9300000199")
    r = await buyer.post("/api/support/tickets", {"category": "order", "subject": "Need invoice", "message": "Please send the GST invoice"})
    assert r.status_code == 201, r.text
    tid = r.json()["id"]
    res = await asyncio.gather(
        *[buyer.post(f"/api/support/tickets/{tid}/messages", {"body": f"Any update {i}?"}) for i in range(3)],
        *[admin.post(f"/api/admin/tickets/{tid}/reply", {"body": f"Looking into it {i}", "status": "resolved"}) for i in range(2)],
        buyer.post(f"/api/support/tickets/{tid}/close"),
        buyer.post(f"/api/support/tickets/{tid}/close"),
        buyer.post(f"/api/support/tickets/{tid}/rating", {"rating": 2, "comment": "slow"}),
        buyer.post(f"/api/support/tickets/{tid}/rating", {"rating": 5, "comment": "fine"}),
        buyer.post("/api/notifications/read-all"),
        buyer.post("/api/notifications/read-all"),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    ratings = [x for x in res[7:9] if x.status_code == 200]
    assert len(ratings) <= 1, [x.status_code for x in res[7:9]]
