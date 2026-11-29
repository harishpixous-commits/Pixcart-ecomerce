"""Permission bundles: named sets of permissions to start a role from."""
from __future__ import annotations

from app.core.permissions import BUNDLES, PERMISSIONS


def test_every_bundle_uses_only_real_permissions():
    for code, (_n, _d, perms) in BUNDLES.items():
        assert set(perms) <= set(PERMISSIONS), code


async def test_bundles_are_listed_and_add_their_permissions_to_a_role(admin):
    got = (await admin.get("/api/admin/permission-bundles")).json()["items"]
    fin = next(b for b in got if b["code"] == "finance_team")
    assert {"refunds", "payouts", "reports"} <= set(fin["permissions"])

    r = await admin.post("/api/admin/roles", {"name": "Money desk", "permissions": ["orders"], "bundles": ["finance_team"]})
    assert r.status_code == 201, r.text
    assert {"orders", "refunds", "payouts", "reports", "audit", "dashboard"} <= set(r.json()["permissions"])
    code = r.json()["code"]
    r2 = await admin.put(f"/api/admin/roles/{code}", {"name": "Money desk", "permissions": [], "bundles": ["order_desk"]})
    assert r2.status_code == 200 and "support" in r2.json()["permissions"] and "refunds" not in r2.json()["permissions"]
    bad = await admin.post("/api/admin/roles", {"name": "Bad bundle", "bundles": ["nope"]})
    assert bad.status_code == 400 and "unknown_bundle" in bad.text
