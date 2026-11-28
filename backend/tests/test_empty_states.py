"""Empty shop, brand-new account: every read route answers without a server error (an empty list, a 404 or a 4xx, never a 500)."""
import re


async def _bare(c, headers, admin_routes):
    from app.main import app
    bad, n = [], 0
    for path, ops in app.openapi()["paths"].items():
        if path.startswith("/api/admin") != admin_routes or "webhook" in path or "/auth/" in path or "download" in path or "export" in path:
            continue
        if "get" not in ops:
            continue
        url = re.sub(r"\{[^}]+\}", "00000000-0000-0000-0000-000000000000", path)
        r = await c.get(url, headers=headers)
        n += 1
        if r.status_code >= 500:
            bad.append((path, r.status_code))
    assert n > 90
    assert not bad, bad[:30]


async def test_staff_read_routes_on_an_empty_shop(client, admin):
    await _bare(client, admin.h(), True)


async def test_customer_read_routes_for_a_brand_new_account(client):
    from tests.conftest import login_phone
    u = await login_phone(client, "9880000126", name="Brand New")
    await _bare(client, u.h(), False)
