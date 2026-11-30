"""With thousands of products and orders, the storefront, seller and admin lists still answer fast."""
from __future__ import annotations

import time
import uuid

from sqlalchemy import text

from app.db import SessionLocal
from tests.conftest import login_phone
from tests.test_orders import add_address, key, marketplace


async def _clone(s, table: str, source_id, n: int, fixed: dict, unique_suffix: list[str], skip=("search_vector",)):
    cols = [r[0] for r in (await s.execute(text("select column_name from information_schema.columns where table_name=:t and is_generated='NEVER' order by ordinal_position"), {"t": table})).all()]
    cols = [c for c in cols if c not in skip]
    sel = []
    for c in cols:
        if c == "id":
            sel.append("gen_random_uuid()")
        elif c in fixed:
            sel.append(fixed[c])
        elif c in unique_suffix:
            sel.append(f"{c} || '-' || g")
        else:
            sel.append(c)
    await s.execute(text(f"insert into {table} ({','.join(cols)}) select {','.join(sel)} from {table}, generate_series(1,{n}) g where id=:i"), {"i": source_id})


async def test_lists_stay_fast_with_thousands_of_products_and_orders(client, admin, categories):
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    buyer = await login_phone(client, "9880000821", "Big Buyer")
    addr = await add_address(buyer, state="33")
    r = await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    assert r.status_code == 200
    q = await buyer.post("/api/checkout/quote", {"address_id": addr, "payment_method": "cod"})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key(), "expected_total": q.json()["summary"]["grand_total"]})
    assert r.status_code == 201, r.text
    oid = r.json()["order"]["id"]
    async with SessionLocal() as s:
        await _clone(s, "products", shirt["id"], 3000, {"title": "title || ' ' || g"}, ["slug"])
        await s.execute(text("update products set title = title where false"))
        await s.commit()
    async with SessionLocal() as s:
        # clone each order with its packages, fresh numbers and idempotency keys
        await s.execute(text("""
            create temp table om as select o.id old, gen_random_uuid() new, g from orders o, generate_series(1,2000) g where o.id=:i"""), {"i": oid})
        ocols = [r[0] for r in (await s.execute(text("select column_name from information_schema.columns where table_name='orders' and is_generated='NEVER' order by ordinal_position"))).all()]
        sel = []
        for c in ocols:
            sel.append({"id": "om.new", "number": "o.number || '-' || om.g", "idempotency_key": "o.idempotency_key || '-' || om.g"}.get(c, "o." + c))
        await s.execute(text(f"insert into orders ({','.join(ocols)}) select {','.join(sel)} from orders o join om on om.old=o.id"))
        scols = [r[0] for r in (await s.execute(text("select column_name from information_schema.columns where table_name='sub_orders' and is_generated='NEVER' order by ordinal_position"))).all()]
        sel = []
        for c in scols:
            sel.append({"id": "gen_random_uuid()", "order_id": "om.new", "number": "so.number || '-' || om.g"}.get(c, "so." + c))
        await s.execute(text(f"insert into sub_orders ({','.join(scols)}) select {','.join(sel)} from sub_orders so join om on om.old=so.order_id"))
        await s.commit()
    me = buyer
    seller = tn
    paths = [
        (None, "/api/catalog/products"), (None, "/api/catalog/products?q=shirt"), (None, "/api/catalog/products?q=silk+festive&sort=price_asc&page=30"),
        (None, "/api/catalog/suggest?q=shi"), (None, "/api/catalog/suggest?q=silk"), (None, "/api/catalog/home"), (None, "/api/catalog/deals"), (None, "/api/catalog/top"), (None, "/api/catalog/categories"), (None, "/api/catalog/products?category=fashion"), (None, "/api/catalog/products?in_stock=true&min_rating=3&sort=popular"),
        (admin, "/api/admin/products"), (admin, "/api/admin/products?q=shirt"), (admin, "/api/admin/orders"), (admin, "/api/admin/orders?page=50"),
        (admin, "/api/admin/returns"), (admin, "/api/admin/refunds"), (admin, "/api/admin/payouts"),
        (seller, "/api/seller/products"), (seller, "/api/seller/orders"), (seller, "/api/seller/orders?page=20"), (seller, "/api/seller/returns"), (seller, "/api/seller/payouts"),
        (seller, "/api/seller/dashboard"),
        (me, "/api/orders"),
    ]
    slow = []
    for who, path in paths:
        t = time.perf_counter()
        r = await (who or client).get(path)
        dt = time.perf_counter() - t
        assert r.status_code == 200, (path, r.status_code, r.text[:150])
        print(f"TIMING {path} {dt:.2f}s {len(r.content)} bytes")
        if dt > 1.0:
            slow.append((path, round(dt, 2)))
        assert len(r.content) < 600_000, (path, len(r.content))
    assert not slow, slow


async def test_reviews_stay_fast_with_thousands_on_one_product(client, admin, categories):
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    async with SessionLocal() as s:
        await s.execute(text("insert into users (id, phone, name, is_admin, is_active, created_at, updated_at) select gen_random_uuid(), '6' || lpad(g::text, 9, '0'), 'Reviewer ' || g, false, true, now(), now() from generate_series(1,4000) g"))
        await s.execute(text("""insert into reviews (id, product_id, user_id, sub_order_id, verified, rating, title, body, status, media, media_status, seller_reply, helpful_count, report_count, created_at, updated_at)
            select gen_random_uuid(), :p, u.id, null, false, 1 + (row_number() over ())::int % 5, 'Title', repeat('good ', 60), case when (row_number() over ()) % 10 = 0 then 'pending' else 'published' end, '[]'::jsonb, 'published', '', 0, 0, now() - (row_number() over ()) * interval '1 minute', now()
            from users u where u.phone like '6%'"""), {"p": shirt["id"]})
        await s.commit()
    slug = shirt["slug"]
    slow = []
    for who, path in [(None, f"/api/catalog/products/{slug}/reviews"), (None, f"/api/catalog/products/{slug}/reviews?page=100&sort=helpful"), (None, f"/api/catalog/products/{slug}"),
                      (admin, "/api/admin/reviews"), (admin, "/api/admin/reviews?status=pending"), (tn, "/api/seller/reviews")]:
        t = time.perf_counter()
        r = await (who or client).get(path)
        dt = time.perf_counter() - t
        assert r.status_code == 200, (path, r.status_code, r.text[:150])
        print(f"TIMING {path} {dt:.2f}s {len(r.content)} bytes")
        if dt > 1.0:
            slow.append((path, round(dt, 2)))
        assert len(r.content) < 400_000, (path, len(r.content))
    assert not slow, slow
