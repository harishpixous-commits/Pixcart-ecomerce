"""Emoji and other scripts are saved and read back unchanged; odd Unicode never ends as a server error."""
import re

from tests.conftest import login_phone

TEXT = "Priya 😀 தமிழ் 你好 مرحبا 👩‍👩‍👧"
FANCY = "😀 \u202eevil\u202c مرحبا 你好 \u0301\u0301"


def _strings(x):
    if isinstance(x, str):
        yield x
    elif isinstance(x, dict):
        for v in x.values():
            yield from _strings(v)
    elif isinstance(x, list):
        for v in x:
            yield from _strings(v)


async def test_emoji_and_other_scripts_round_trip(client, categories):
    u = await login_phone(client, "9880000797", name="Round Trip")
    r = await u.post("/api/addresses", {"full_name": TEXT, "phone": "9876500000", "line1": "4 Lake View St 🏠", "city": "Chennai", "state_code": "33", "pincode": "600028"})
    assert r.status_code == 201, r.text
    got = (await u.get("/api/addresses")).json()
    first = (got if isinstance(got, list) else got["items"])[0]
    assert first["full_name"] == TEXT and first["line1"] == "4 Lake View St 🏠"
    t = await u.post("/api/support/tickets", {"category": "order", "subject": "Need help 🙏", "message": TEXT})
    assert t.status_code == 201, t.text
    back = list(_strings((await u.get(f"/api/support/tickets/{t.json()['id']}")).json()))
    assert TEXT in back and "Need help 🙏" in back


async def test_odd_unicode_text_never_server_error_on_customer_write_routes(client, categories):
    from app.main import app
    u = await login_phone(client, "9880000798", name="Unicode Customer")
    fields = ["name", "title", "label", "comment", "text", "note", "reason", "message", "description", "code", "q", "line1", "city", "subject", "body"]
    bodies = ({f: FANCY for f in fields}, {"name": "😀" * 5000, "title": "\u202e" * 3000, "text": "a\u0301" * 20000, "reason": "\uffff\ufffe"})
    bad, n = [], 0
    for path, ops in app.openapi()["paths"].items():
        if path.startswith("/api/admin") or "webhook" in path or "/auth/" in path or any(x in path for x in ("logout", "backup", "restore", "purge", "import")):
            continue
        for m in ops:
            if m not in ("post", "put", "patch"):
                continue
            url = re.sub(r"\{[^}]+\}", "00000000-0000-0000-0000-000000000000", path)
            for body in bodies:
                r = await client.request(m.upper(), url, json=body, headers=u.h())
                n += 1
                if r.status_code >= 500:
                    bad.append((m, path, r.status_code))
    assert n > 100
    assert not bad, bad[:30]
