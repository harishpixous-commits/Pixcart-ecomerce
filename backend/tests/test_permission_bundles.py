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


async def test_a_bundle_cannot_hand_out_permissions_the_person_lacks(admin, client):
    r = await admin.post("/api/admin/roles", {"name": "Order lead", "permissions": ["orders", "staff"]})
    code = r.json()["code"]
    assert (await admin.post("/api/admin/staff", {"email": "lead2@kadai.in", "name": "Lead", "role": code, "password": "Warehouse@2026x"})).status_code == 201
    token = (await client.post("/api/auth/login", json={"email": "lead2@kadai.in", "password": "Warehouse@2026x"})).json()["access_token"]
    h = {"Authorization": f"Bearer {token}"}
    assert (await client.get("/api/admin/permission-bundles", headers=h)).status_code == 200
    # finance_team includes refunds and payouts, which this person does not hold
    r = await client.post("/api/admin/roles", json={"name": "Sneaky money", "bundles": ["finance_team"]}, headers=h)
    assert r.status_code == 403 and "payouts" in r.text
    # order_desk also needs customers and support, which they lack
    assert (await client.post("/api/admin/roles", json={"name": "Desk copy", "bundles": ["order_desk"]}, headers=h)).status_code == 403


async def test_the_permission_list_says_when_the_feature_behind_a_permission_is_off(admin):
    def flags(r):
        return {p["code"]: p["module_on"] for p in r.json()["items"]}

    assert all(flags(await admin.get("/api/admin/permissions")).values())
    assert (await admin.put("/api/admin/shop-assistant/settings", {"enabled": False})).status_code == 200
    f = flags(await admin.get("/api/admin/permissions"))
    assert f["shop_assistant"] is False and f["shop_assistant_kb"] is False and f["shop_assistant_chats"] is False
    assert f["orders"] is True and f["delivery"] is True
