"""A seller changing price, stock or availability while shoppers check out never gives a server error or a negative stock."""
from __future__ import annotations

import asyncio
import uuid

from app.db import SessionLocal
from app.models import Variant
from tests.conftest import login_phone
from tests.test_orders import add_address, key, marketplace


async def test_seller_edits_while_shoppers_order(client, admin, categories):
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    vid = cable["variants"][0]["id"]
    buyers = [await login_phone(client, f"93200000{i:02d}") for i in range(8)]
    addrs = [await add_address(b, state="29") for b in buyers]
    for b in buyers:
        assert (await b.post("/api/cart/items", {"variant_id": vid, "qty": 2})).status_code == 200
    edits = [
        ka.patch(f"/api/seller/variants/{vid}", {"price_paise": 25000 + 100 * i, "stock": 12 - i})
        for i in range(6)
    ] + [ka.patch(f"/api/seller/variants/{vid}", {"is_active": False}), ka.patch(f"/api/seller/variants/{vid}", {"is_active": True})]
    orders = [b.post("/api/orders", {"address_id": a, "payment_method": "cod", "idempotency_key": key()}) for b, a in zip(buyers, addrs, strict=True)]
    results = await asyncio.gather(*edits, *orders)
    bad = [(r.status_code, r.text[:160]) for r in results if r.status_code >= 500]
    assert not bad, bad
    async with SessionLocal() as s:
        v = await s.get(Variant, uuid.UUID(vid))
        assert v.stock >= 0


async def test_approve_reject_and_archive_at_once(client, admin, categories):
    from tests.conftest import upload_image

    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    img = await upload_image(client, ka)
    r = await ka.post("/api/seller/products", {"category_id": categories["mobiles"], "title": "Race Charger", "brand": "Acme", "description": "A well made product with great materials and finish.",
                                               "highlights": ["Durable"], "specs": {"Material": "Cotton"}, "hsn_code": "6205", "gst_bps": 500, "images": [img],
                                               "variants": [{"sku": "RC-1", "options": {}, "mrp_paise": 50000, "price_paise": 40000, "stock": 5}]})
    assert r.status_code == 201, r.text
    pid = r.json()["id"]
    assert (await ka.post(f"/api/seller/products/{pid}/submit")).status_code == 200
    results = await asyncio.gather(
        admin.post(f"/api/admin/products/{pid}/approve"), admin.post(f"/api/admin/products/{pid}/approve"),
        admin.post(f"/api/admin/products/{pid}/reject", {"reason": "Blurry photos, please retake"}),
        ka.post(f"/api/seller/products/{pid}/archive"), ka.post(f"/api/seller/products/{pid}/archive"),
    )
    bad = [(r.status_code, r.text[:160]) for r in results if r.status_code >= 500]
    assert not bad, bad
    r = await admin.get(f"/api/admin/products/{pid}")
    assert r.status_code == 200 and r.json()["status"] in {"approved", "rejected", "archived"}


async def test_seller_ship_and_every_cancel_at_once_give_no_server_error(client, admin, categories):
    from app.models import SubOrder

    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    vid = cable["variants"][0]["id"]
    buyer = await login_phone(client, "9300000099")
    addr = await add_address(buyer, state="29")
    await buyer.post("/api/cart/items", {"variant_id": vid, "qty": 1})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})
    assert r.status_code == 201, r.text
    order = r.json()["order"]
    sub_id = (await buyer.get(f"/api/orders/{order['id']}")).json()["sub_orders"][0]["id"]
    assert (await ka.post(f"/api/seller/orders/{sub_id}/confirm")).status_code == 200
    assert (await ka.post(f"/api/seller/orders/{sub_id}/pack")).status_code == 200
    res = await asyncio.gather(
        ka.post(f"/api/seller/orders/{sub_id}/ship", {"courier_name": "DTDC", "tracking_number": "AWB777"}),
        ka.post(f"/api/seller/orders/{sub_id}/ship", {"courier_name": "DTDC", "tracking_number": "AWB777"}),
        ka.post(f"/api/seller/orders/{sub_id}/cancel", {"reason": "out_of_stock"}),
        admin.post(f"/api/admin/sub-orders/{sub_id}/cancel", {"reason": "Customer asked to cancel"}),
        buyer.post(f"/api/orders/{order['id']}/cancel", {"reason": "Changed my mind"}),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:120]) for x in res]
    async with SessionLocal() as s:
        sub = await s.get(SubOrder, uuid.UUID(sub_id), populate_existing=True)
        assert sub.status in ("shipped", "cancelled")


async def test_redeeming_points_five_times_at_once_never_spends_more_than_the_balance(client, admin, categories):
    buyer = await login_phone(client, "9770000031")
    assert (await admin.put("/api/admin/growth/settings", {"loyalty": {"enabled": True, "min_redeem_points": 100, "max_redeem_percent": 50, "point_value_paise": 100}})).status_code == 200
    assert (await admin.post("/api/admin/growth/loyalty/adjust", {"user_id": buyer.user["id"], "points": 300, "note": "Goodwill"})).status_code == 200
    res = await asyncio.gather(*[buyer.post("/api/loyalty/redeem", {"points": 100}) for _ in range(5)])
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:120]) for x in res]
    ok = [x for x in res if x.status_code == 200]
    assert len(ok) == 3, [(x.status_code, x.text[:80]) for x in res]
    assert len({x.json()["code"] for x in ok}) == 3
    assert (await buyer.get("/api/loyalty")).json()["balance"] == 0


async def test_overlapping_bulk_stock_edits_in_opposite_order_never_deadlock(client, admin, categories):
    from sqlalchemy import select as _select

    from tests.test_promotions import setup

    tn, _ka, shirt, _ = await setup(client, admin, categories)
    vid0 = uuid.UUID(shirt["variants"][0]["id"])
    ids = [vid0]
    async with SessionLocal() as s:
        base = (await s.execute(_select(Variant).where(Variant.id == vid0))).scalar_one()
        cols = {c.key: getattr(base, c.key) for c in Variant.__table__.columns}
        for n in range(1, 6):
            new = dict(cols, id=uuid.uuid4(), sku=f"BULK-RACE-{n}")
            s.add(Variant(**new))
            ids.append(new["id"])
        await s.commit()
    fwd, rev = [str(i) for i in ids], [str(i) for i in reversed(ids)]
    calls = [tn.post("/api/seller/variants/bulk-edit", {"variant_ids": fwd if n % 2 else rev, "action": "stock_add", "value": 1, "dry_run": False}) for n in range(10)]
    res = await asyncio.gather(*calls)
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    ok = sum(1 for x in res if x.status_code == 200)
    async with SessionLocal() as s:
        stocks = [v.stock for v in (await s.execute(_select(Variant).where(Variant.id.in_(ids)))).scalars()]
    assert len(set(stocks)) == 1 and stocks[0] == 10 + ok


async def test_overlapping_csv_bulk_edits_in_opposite_row_order_never_fail(client, admin, categories):
    from sqlalchemy import select as _select

    from tests.test_promotions import setup

    tn, _ka, shirt, _ = await setup(client, admin, categories)
    vid0 = uuid.UUID(shirt["variants"][0]["id"])
    ids = [vid0]
    async with SessionLocal() as s:
        base = (await s.execute(_select(Variant).where(Variant.id == vid0))).scalar_one()
        cols = {c.key: getattr(base, c.key) for c in Variant.__table__.columns}
        for n in range(1, 6):
            new = dict(cols, id=uuid.uuid4(), sku=f"CSV-RACE-{n}")
            s.add(Variant(**new))
            ids.append(new["id"])
        await s.commit()

    def csv_of(order):
        return ("id,stock\n" + "\n".join(f"{i},25" for i in order) + "\n").encode()

    calls = [tn.post("/api/seller/variants/bulk-edit.csv", params={"dry_run": "false"}, files={"file": ("v.csv", csv_of(ids if n % 2 else list(reversed(ids))), "text/csv")}) for n in range(10)]
    res = await asyncio.gather(*calls)
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    async with SessionLocal() as s:
        stocks = {v.stock for v in (await s.execute(_select(Variant).where(Variant.id.in_(ids)))).scalars()}
    assert stocks == {25}


async def test_unconfirmed_sweep_run_by_workers_and_customer_cancels_at_once_never_fail(client, admin, categories):
    from datetime import timedelta

    from sqlalchemy import select, update

    from app.db import utcnow
    from app.models import SubOrder
    from app.services.orders import cancel_unconfirmed
    from tests.test_phase2_money import setup

    tn, _ka, shirt, _ = await setup(client, admin, categories)
    vid = shirt["variants"][0]["id"]
    buyers, order_ids = [], []
    for i in range(5):
        b = await login_phone(client, f"96000008{i:02d}")
        addr = await add_address(b, state="33")
        await b.post("/api/cart/items", {"variant_id": vid, "qty": 1})
        o = (await b.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})).json()["order"]
        buyers.append(b)
        order_ids.append(o["id"])
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).values(created_at=utcnow() - timedelta(hours=80)))
        await s.commit()

    async def sweep():
        try:
            async with SessionLocal() as s:
                await cancel_unconfirmed(s)
            return "ok"
        except Exception as exc:  # noqa: BLE001
            return repr(exc)[:200]

    res = await asyncio.gather(sweep(), sweep(), sweep(), *[b.post(f"/api/orders/{oid}/cancel", {"reason": "Changed my mind"}) for b, oid in zip(buyers, order_ids, strict=True)])
    bad = [r if isinstance(r, str) else (r.status_code, r.text[:150]) for r in res if (r != "ok" if isinstance(r, str) else r.status_code >= 500)]
    assert not bad, bad
    async with SessionLocal() as s:
        stock = (await s.execute(select(Variant.stock).where(Variant.id == uuid.UUID(vid)))).scalar_one()
    assert stock == 10


async def test_deal_sync_ending_deals_while_orders_are_placed_never_fails(client, admin, categories):
    from datetime import timedelta

    from app.db import utcnow
    from sqlalchemy import select

    from app.models import Deal, Product
    from app.services import deals as deals_svc
    from tests.test_phase2_money import setup

    tn, _ka, shirt, _ = await setup(client, admin, categories)
    vid = uuid.UUID(shirt["variants"][0]["id"])
    async with SessionLocal() as s:
        v = (await s.execute(select(Variant).where(Variant.id == vid))).scalar_one()
        p = (await s.execute(select(Product).where(Product.id == v.product_id))).scalar_one()
        s.add(Deal(seller_id=p.seller_id, product_id=p.id, variant_id=vid, kind="lightning", deal_price_paise=v.price_paise, regular_price_paise=v.mrp_paise,
                   starts_at=utcnow() - timedelta(hours=2), ends_at=utcnow() - timedelta(minutes=1), sold_qty=0, status="active", note=""))
        await s.commit()
    buyers = []
    for i in range(6):
        b = await login_phone(client, f"96000008{50 + i}")
        addr = await add_address(b, state="33")
        await b.post("/api/cart/items", {"variant_id": str(vid), "qty": 1})
        buyers.append((b, addr))

    async def sync():
        try:
            async with SessionLocal() as s:
                await deals_svc.sync(s, force=True)
                await s.commit()
            return "ok"
        except Exception as exc:  # noqa: BLE001
            return repr(exc)[:200]

    res = await asyncio.gather(sync(), sync(), sync(), *[b.post("/api/orders", {"address_id": a, "payment_method": "cod", "idempotency_key": key()}) for b, a in buyers])
    bad = [x if isinstance(x, str) else (x.status_code, x.text[:150]) for x in res if (x != "ok" if isinstance(x, str) else x.status_code >= 500)]
    assert not bad, bad
