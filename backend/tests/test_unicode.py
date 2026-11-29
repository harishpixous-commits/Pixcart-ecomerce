"""Emoji and other scripts are saved and read back unchanged; odd Unicode never ends as a server error."""
import re

from app.db import SessionLocal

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


ODD_HEADERS = [
    {"Authorization": "Bearer " + "a" * 9000}, {"Authorization": "Bearer a.b.c"}, {"Authorization": "Bearer "}, {"Authorization": "Basic !!!"},
    {"Authorization": "Bearer eyJhbGciOiJub25lIn0.eyJzdWIiOiIxIn0."}, {"Cookie": "x=" + "y" * 7000}, {"Cookie": "a=b; ; =; =="},
    {"Accept-Language": "xx-ZZ;q=abc,*;q=9," + "en," * 2000},
    {"X-Forwarded-For": "a" * 5000}, {"X-Forwarded-For": "::1,,,  ,999.999.999.999"}, {"X-Real-IP": "not an ip"},
    {"Accept": "*/*;q=x, application/json;q=-1"}, {"User-Agent": ""}, {"User-Agent": "u" * 5000}, {"Origin": "null"}, {"Referer": "http://[::1"},
    {"Content-Type": "application/json; charset=utf-7"}, {"Content-Length": "99999999"},
]


async def test_odd_request_headers_never_server_error(client, categories):
    from app.main import app
    paths = [re.sub(r"\{[^}]+\}", "00000000-0000-0000-0000-000000000000", p) for p, ops in app.openapi()["paths"].items()
             if "get" in ops and p.startswith("/api") and not any(x in p for x in ("/admin", "download", "export", "webhook"))][:60]
    paths += ["/api/auth/me", "/api/site", "/api/cart", "/api/orders"]
    bad, n = [], 0
    for h in ODD_HEADERS:
        for p in paths:
            try:
                r = await client.get(p, headers=h)
            except Exception as e:
                if "Content-Length" in h:
                    continue  # the test client itself refuses a body length that does not match
                bad.append((p, h, repr(e)[:80])); continue
            n += 1
            if r.status_code >= 500:
                bad.append((p, list(h)[0], r.status_code))
    assert n > 500
    assert not bad, bad[:20]


async def test_saving_the_same_product_many_times_at_once_is_not_a_server_error(client, admin, categories):
    import asyncio

    from tests.test_phase2_money import setup
    tn, ka, shirt, phone = await setup(client, admin, categories)
    u = await login_phone(client, "9880000800", name="Wish Racer")
    results = await asyncio.gather(*[u.put(f"/api/wishlist/{shirt['id']}") for _ in range(8)])
    assert all(r.status_code == 200 for r in results), [r.status_code for r in results]
    assert len((await u.get("/api/wishlist")).json()["items"]) == 1


async def test_the_same_action_many_times_at_once_is_never_a_server_error(client, admin, categories):
    import asyncio

    from tests.test_phase2_money import setup
    tn, ka, shirt, phone = await setup(client, admin, categories)
    slug, vid = shirt["slug"], shirt["variants"][0]["id"]
    asker = await login_phone(client, "9880000810", name="Asker")
    q = (await asker.post(f"/api/catalog/products/{slug}/questions", {"text": "Is this shirt pure cotton or a blend?"})).json()
    ans = (await tn.post(f"/api/seller/questions/{q['id']}/answer", {"text": "Pure handloom cotton, pre-washed."})).json()
    u = await login_phone(client, "9880000811", name="Racer")
    calls = {
        "cart add": lambda: u.post("/api/cart/items", {"variant_id": vid, "qty": 1}),
        "stock alert": lambda: u.post("/api/alerts/stock", {"variant_id": vid}),
        "helpful vote": lambda: u.post(f"/api/answers/{ans['id']}/helpful"),
        "report": lambda: u.post("/api/qa/report", {"kind": "question", "id": q["id"]}),
        "review": lambda: u.put(f"/api/catalog/products/{slug}/reviews", {"rating": 5, "title": "Great", "body": "Lovely shirt, fits well."}),
        "address": lambda: u.post("/api/addresses", {"full_name": "Priya S", "phone": "9876500000", "line1": "4 Lake View St", "city": "Chennai", "state_code": "33", "pincode": "600028", "is_default": True}),
        "coupon check": lambda: u.get("/api/cart"),
    }
    bad = {}
    for name, call in calls.items():
        res = await asyncio.gather(*[call() for _ in range(8)])
        if any(r.status_code >= 500 for r in res):
            bad[name] = [r.status_code for r in res]
    assert not bad, bad
    async with SessionLocal() as s:
        from sqlalchemy import func, select
        from app.models import Address
        assert (await s.execute(select(func.count()).select_from(Address).where(Address.is_default.is_(True)))).scalar_one() == 1


async def test_address_fields_at_their_exact_maximum_are_saved_and_one_over_is_refused(client, categories):
    u = await login_phone(client, "9880000802", name="Max Length")
    e = "😀"
    ok = {"full_name": e * 120, "phone": "9876500000", "line1": e * 200, "line2": e * 200, "landmark": e * 120, "city": e * 80,
          "state_code": "33", "pincode": "600028", "label": e * 40, "instructions": e * 300}
    r = await u.post("/api/addresses", ok)
    assert r.status_code == 201, r.text
    assert r.json()["line1"] == e * 200 and r.json()["city"] == e * 80
    for field, n in (("full_name", 121), ("line1", 201), ("line2", 201), ("landmark", 121), ("city", 81), ("label", 41), ("instructions", 301)):
        bad = dict(ok, **{field: "a" * n})
        x = await u.post("/api/addresses", bad)
        assert x.status_code == 422, (field, x.status_code, x.text[:200])


async def test_the_same_push_token_registered_at_once_by_two_people_is_never_a_server_error(client, categories):
    import asyncio
    a = await login_phone(client, "9880000804", name="Push A")
    b = await login_phone(client, "9880000805", name="Push B")
    token = "t" * 40
    rs = await asyncio.gather(*[(a if i % 2 == 0 else b).post("/api/push/tokens", {"token": token, "platform": "android", "app": "shop"}) for i in range(6)])
    assert all(r.status_code < 500 for r in rs), [(r.status_code, r.text[:120]) for r in rs]
    assert any(r.status_code in (200, 201) for r in rs), rs[0].text


async def test_gift_card_redeemed_many_times_at_once_pays_out_once(client, admin, categories):
    import asyncio
    from sqlalchemy import func, select
    from app.models import GiftCardUse
    buyer = await login_phone(client, "9880000808", name="Gift Racer")
    assert (await admin.put("/api/admin/growth/settings", {"gift_cards": {"enabled": True, "min_paise": 10000, "max_paise": 100000}})).status_code == 200
    card = (await admin.post("/api/admin/growth/gift-cards", {"amount_paise": 20000})).json()["items"][0]
    rs = await asyncio.gather(*[buyer.post("/api/gift-cards/redeem", {"code": card["code"], "amount_paise": 12000}) for _ in range(8)])
    assert all(r.status_code < 500 for r in rs), [(r.status_code, r.text[:100]) for r in rs]
    assert sum(r.status_code == 200 for r in rs) == 1, [(r.status_code, r.text[:100]) for r in rs]
    async with SessionLocal() as s:
        used = (await s.execute(select(func.coalesce(func.sum(GiftCardUse.amount_paise), 0)))).scalar_one()
    assert used == 12000
