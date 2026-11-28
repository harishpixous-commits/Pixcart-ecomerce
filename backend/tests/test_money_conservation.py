"""Money conservation: a customer who returns everything from an order paid with a platform coupon leaves each seller's ledger at zero,
and the refund total is what the items cost after the discount."""
from __future__ import annotations

import uuid

from sqlalchemy import func, select

from app.db import SessionLocal, utcnow
from app.models import LedgerEntry, Variant
from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key, setup, ship_and_deliver


async def test_returning_everything_zeroes_each_sellers_ledger(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    assert (await admin.post("/api/admin/coupons", {"code": "SAVE10", "kind": "percent", "value": 1000, "show_on_checkout": False})).status_code == 201
    buyer = await login_phone(client, "9500000321", name="Returner")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 2})
    await buyer.post("/api/cart/items", {"variant_id": phone["variants"][0]["id"], "qty": 1})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key(), "coupon_code": "SAVE10"})
    assert r.status_code == 201, r.text
    order = r.json()["order"]
    subs = order["sub_orders"]
    assert len(subs) == 2
    for sub in subs:
        seller = tn if sub["seller"]["name"] == "Kovai Textiles" else ka
        await ship_and_deliver(seller, sub["id"], marketplace_courier=True)
    returnable = (await buyer.get(f"/api/orders/{order['id']}/returnable")).json()["items"]
    refunds = 0
    for sub in subs:
        seller = tn if sub["seller"]["name"] == "Kovai Textiles" else ka
        items = [{"order_item_id": i["order_item_id"], "qty": i["qty_left"]} for i in returnable[sub["id"]]]
        assert items, sub
        r = await buyer.post("/api/returns", {"sub_order_id": sub["id"], "items": items, "reason": "size_fit", "refund_upi": "priya@okaxis"})
        assert r.status_code == 201, r.text
        refunds += r.json()["refund_amount"]
        rid = r.json()["id"]
        assert (await seller.post(f"/api/seller/returns/{rid}", {"action": "approve"})).status_code == 200
        assert (await seller.post(f"/api/seller/returns/{rid}", {"action": "received"})).status_code == 200
    items_paid = order["grand_total"] - order.get("shipping_total", 0) - order.get("cod_fee", 0)
    async with SessionLocal() as s:
        for who in (tn, ka):
            total = (await s.execute(select(func.coalesce(func.sum(LedgerEntry.amount), 0)).where(LedgerEntry.seller_id == uuid.UUID(who.seller_id)))).scalar_one()
            assert total == 0, (who.seller_id, total)
    assert refunds == items_paid == order["grand_total"] and order["discount_total"] > 0


async def test_returning_a_two_unit_line_one_at_a_time_refunds_the_discounted_total_once(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    assert (await admin.post("/api/admin/coupons", {"code": "SAVE10", "kind": "percent", "value": 1000, "show_on_checkout": False})).status_code == 201
    buyer = await login_phone(client, "9500000322", name="Partial Returner")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 2})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key(), "coupon_code": "SAVE10"})
    assert r.status_code == 201, r.text
    order = r.json()["order"]
    sub = order["sub_orders"][0]
    await ship_and_deliver(tn, sub["id"], marketplace_courier=True)
    refunds = 0
    for step in range(2):
        line = (await buyer.get(f"/api/orders/{order['id']}/returnable")).json()["items"][sub["id"]][0]
        assert line["qty_left"] == 2 - step
        r = await buyer.post("/api/returns", {"sub_order_id": sub["id"], "items": [{"order_item_id": line["order_item_id"], "qty": 1}], "reason": "size_fit", "refund_upi": "priya@okaxis"})
        assert r.status_code == 201, r.text
        refunds += r.json()["refund_amount"]
        rid = r.json()["id"]
        assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "approve"})).status_code == 200
        assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "received"})).status_code == 200
    async with SessionLocal() as s:
        total = (await s.execute(select(func.coalesce(func.sum(LedgerEntry.amount), 0)).where(LedgerEntry.seller_id == uuid.UUID(tn.seller_id)))).scalar_one()
    assert total == 0, total
    assert refunds == order["grand_total"] - order.get("shipping_total", 0) - order.get("cod_fee", 0)


async def test_paid_order_one_part_cancelled_the_other_returned_refunds_exactly_what_was_paid(client, admin, categories, gateway):
    from app.models import Refund
    tn, ka, shirt, phone = await setup(client, admin, categories)
    assert (await admin.post("/api/admin/coupons", {"code": "SAVE10", "kind": "percent", "value": 1000, "show_on_checkout": False})).status_code == 201
    buyer = await login_phone(client, "9500000323", name="Mixed Returner")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 2})
    await buyer.post("/api/cart/items", {"variant_id": phone["variants"][0]["id"], "qty": 1})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "online", "idempotency_key": key(), "coupon_code": "SAVE10"})
    assert r.status_code == 201, r.text
    order, pay = r.json()["order"], r.json()["payment"]
    pid, sig = gateway.pay(pay["razorpay_order_id"])
    v = await buyer.post("/api/payments/razorpay/verify", {"razorpay_order_id": pay["razorpay_order_id"], "razorpay_payment_id": pid, "razorpay_signature": sig})
    assert v.status_code == 200, v.text
    subs = (await buyer.get(f"/api/orders/{order['id']}")).json()["sub_orders"]
    keep = next(s for s in subs if s["seller"]["name"] == "Kovai Textiles")
    drop = next(s for s in subs if s["id"] != keep["id"])
    c = await buyer.post(f"/api/orders/{order['id']}/cancel", {"sub_order_id": drop["id"], "reason": "Ordered by mistake"})
    assert c.status_code == 200, c.text
    await ship_and_deliver(tn, keep["id"], marketplace_courier=True)
    line = (await buyer.get(f"/api/orders/{order['id']}/returnable")).json()["items"][keep["id"]]
    r = await buyer.post("/api/returns", {"sub_order_id": keep["id"], "items": [{"order_item_id": i["order_item_id"], "qty": i["qty_left"]} for i in line], "reason": "size_fit", "refund_upi": "priya@okaxis"})
    assert r.status_code == 201, r.text
    rid = r.json()["id"]
    assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "approve"})).status_code == 200
    assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "received"})).status_code == 200
    async with SessionLocal() as s:
        refunded = (await s.execute(select(func.coalesce(func.sum(Refund.amount_paise), 0)))).scalar_one()
        ledger_total = (await s.execute(select(func.coalesce(func.sum(LedgerEntry.amount), 0)).where(LedgerEntry.seller_id == uuid.UUID(tn.seller_id)))).scalar_one()
    assert refunded == order["grand_total"], (refunded, order["grand_total"])
    assert ledger_total == 0, ledger_total


async def test_returning_an_order_with_a_seller_funded_coupon_refunds_what_was_paid_and_zeroes_the_ledger(client, admin, categories):
    from app.models import Refund
    tn, ka, shirt, phone = await setup(client, admin, categories)
    assert (await tn.post("/api/seller/coupons", {"code": "KOVAI100", "kind": "flat", "value": 10000, "min_order_paise": 50000})).status_code == 201
    buyer = await login_phone(client, "9500000324", name="Seller Coupon Returner")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 2})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key(), "coupon_code": "KOVAI100"})
    assert r.status_code == 201, r.text
    order = r.json()["order"]
    sub = order["sub_orders"][0]
    await ship_and_deliver(tn, sub["id"], marketplace_courier=True)
    line = (await buyer.get(f"/api/orders/{order['id']}/returnable")).json()["items"][sub["id"]]
    r = await buyer.post("/api/returns", {"sub_order_id": sub["id"], "items": [{"order_item_id": i["order_item_id"], "qty": i["qty_left"]} for i in line], "reason": "size_fit", "refund_upi": "priya@okaxis"})
    assert r.status_code == 201, r.text
    rid = r.json()["id"]
    assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "approve"})).status_code == 200
    assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "received"})).status_code == 200
    assert r.json()["refund_amount"] == order["grand_total"] - order.get("shipping_total", 0) - order.get("cod_fee", 0)
    async with SessionLocal() as s:
        total = (await s.execute(select(func.coalesce(func.sum(LedgerEntry.amount), 0)).where(LedgerEntry.seller_id == uuid.UUID(tn.seller_id)))).scalar_one()
    assert total == 0, total


async def test_a_seller_suspended_mid_order_cannot_take_new_orders_or_ship_but_the_buyer_can_cancel(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    buyer = await login_phone(client, "9500000330", name="Suspend Buyer")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})
    assert r.status_code == 201, r.text
    order = r.json()["order"]
    sid = order["sub_orders"][0]["id"]
    assert (await admin.post(f"/api/admin/sellers/{tn.seller_id}/suspend", {"reason": "Fake products reported"})).status_code == 200
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    r2 = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})
    assert r2.status_code == 400 and r2.json()["error"]["code"] == "cart_empty", r2.text
    assert (await tn.post(f"/api/seller/orders/{sid}/confirm")).status_code == 403
    assert (await buyer.post(f"/api/orders/{order['id']}/cancel", {"reason": "Ordered by mistake"})).status_code == 200


async def test_a_price_change_between_the_quote_and_the_order_is_refused_until_the_buyer_sees_the_new_total(client, admin, categories):
    from sqlalchemy import update
    from app.models import Variant
    tn, ka, shirt, phone = await setup(client, admin, categories)
    buyer = await login_phone(client, "9500000331", name="Price Watcher")
    addr = await add_address(buyer, state="33")
    vid = shirt["variants"][0]["id"]
    await buyer.post("/api/cart/items", {"variant_id": vid, "qty": 1})
    shown = (await buyer.post("/api/checkout/quote", {"address_id": addr, "payment_method": "cod"})).json()["summary"]["grand_total"]
    async with SessionLocal() as s:
        await s.execute(update(Variant).where(Variant.id == uuid.UUID(vid)).values(price_paise=120000))
        await s.commit()
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key(), "expected_total": shown})
    assert r.status_code == 409 and r.json()["error"]["code"] == "total_changed", r.text
    again = (await buyer.post("/api/checkout/quote", {"address_id": addr, "payment_method": "cod"})).json()["summary"]["grand_total"]
    assert again == 120000
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key(), "expected_total": again})
    assert r.status_code == 201 and r.json()["order"]["grand_total"] == 120000, r.text


async def test_checkout_refuses_cod_over_the_limit_cod_switched_off_too_many_units_and_sold_out_items(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    vid = shirt["variants"][0]["id"]
    buyer = await login_phone(client, "9500000332", name="Refusal Buyer")
    addr = await add_address(buyer, state="33")

    async def order():
        return await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})

    assert (await buyer.post("/api/cart/items", {"variant_id": vid, "qty": 1})).status_code == 200
    try:
        assert (await admin.put("/api/admin/settings", {"cod_max_order_paise": 50000})).status_code == 200
        r = await order()
        assert r.status_code == 400 and r.json()["error"]["code"] == "cod_limit", r.text
        assert (await admin.put("/api/admin/settings", {"cod_max_order_paise": 5000000, "cod_enabled": False})).status_code == 200
        r = await order()
        assert r.status_code == 400 and r.json()["error"]["code"] == "cod_unavailable", r.text
        assert (await admin.put("/api/admin/settings", {"cod_enabled": True, "max_qty_per_item": 1})).status_code == 200
        async with SessionLocal() as s:
            from sqlalchemy import update
            from app.models import CartItem
            await s.execute(update(CartItem).where(CartItem.variant_id == uuid.UUID(vid)).values(qty=2))
            await s.commit()
        r = await order()
        assert r.status_code == 409 and r.json()["error"]["code"] == "cart_changed" and "at most 1" in r.text, r.text
    finally:
        await admin.put("/api/admin/settings", {"cod_max_order_paise": 5000000, "cod_enabled": True, "max_qty_per_item": 10})
    async with SessionLocal() as s:
        from sqlalchemy import update
        await s.execute(update(Variant).where(Variant.id == uuid.UUID(vid)).values(stock=0))
        await s.commit()
    other = await login_phone(client, "9500000333", name="Late Buyer")
    r = await other.post("/api/cart/items", {"variant_id": vid, "qty": 1})
    assert r.status_code == 400 and r.json()["error"]["code"] == "out_of_stock", r.text


async def test_the_checkout_quote_says_why_a_coupon_cannot_be_used(client, admin, categories):
    from datetime import timedelta
    from sqlalchemy import update
    from app.db import utcnow
    from app.models import Coupon
    tn, ka, shirt, phone = await setup(client, admin, categories)
    for code in ("EXPIRED", "SOON", "GONE", "BIGSPEND", "FIRST", "ONCE"):
        assert (await admin.post("/api/admin/coupons", {"code": code, "kind": "flat", "value": 1000, "usage_limit": 100, "per_user_limit": 1, "show_on_checkout": False})).status_code == 201
    async with SessionLocal() as s:
        async def edit(code, **v):
            await s.execute(update(Coupon).where(Coupon.code == code).values(**v))
        await edit("EXPIRED", ends_at=utcnow() - timedelta(days=1))
        await edit("SOON", starts_at=utcnow() + timedelta(days=1))
        await edit("GONE", usage_limit=1, used_count=1)
        await edit("BIGSPEND", min_order_paise=99999999)
        await edit("FIRST", first_order_only=True)
        await s.commit()
    buyer = await login_phone(client, "9500000334", name="Coupon Why")
    addr = await add_address(buyer, state="33")
    vid = shirt["variants"][0]["id"]
    await buyer.post("/api/cart/items", {"variant_id": vid, "qty": 1})

    async def why(code):
        return (await buyer.post("/api/checkout/quote", {"address_id": addr, "payment_method": "cod", "coupon_code": code})).json()["coupon"]["error"]

    assert "expired" in await why("EXPIRED")
    assert "not active yet" in await why("SOON")
    assert "fully used" in await why("GONE")
    assert "more to use this coupon" in await why("BIGSPEND")
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key(), "coupon_code": "ONCE"})
    assert r.status_code == 201, r.text
    await buyer.post("/api/cart/items", {"variant_id": vid, "qty": 1})
    assert "already used" in await why("ONCE")
    assert "first order only" in await why("FIRST")


async def test_review_gates_give_clear_codes_for_non_buyers_own_products_short_text_switched_off_and_own_review_votes(client, admin, categories):
    from sqlalchemy import update
    from app.models import SubOrder
    tn, ka, shirt, phone = await setup(client, admin, categories)
    url = f"/api/catalog/products/{shirt['slug']}/reviews"
    text = "Works well, fits true to size and the cotton feels good."
    stranger = await login_phone(client, "9500000335", name="Gate Stranger")
    buyer = await login_phone(client, "9500000336", name="Gate Buyer")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    r = await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})
    assert r.status_code == 201, r.text
    sid = r.json()["order"]["sub_orders"][0]["id"]
    async with SessionLocal() as s:
        await s.execute(update(SubOrder).where(SubOrder.id == uuid.UUID(sid)).values(status="delivered", delivered_at=utcnow()))
        await s.commit()

    async def write(who, body=text):
        return await who.put(url, {"rating": 5, "title": "Good", "body": body})

    def code(r):
        return r.status_code, r.json()["error"]["code"]

    assert code(await write(stranger)) == (400, "not_purchased")
    assert code(await write(tn)) == (400, "own_product")
    assert (await admin.put("/api/admin/review-settings", {"min_body_chars": 30})).status_code == 200
    assert code(await write(buyer, "Nice")) == (400, "review_too_short")
    assert (await admin.put("/api/admin/review-settings", {"min_body_chars": 0})).status_code == 200
    r = await write(buyer)
    assert r.status_code in (200, 201), r.text
    from app.models import Review
    async with SessionLocal() as s:
        rid = str((await s.execute(select(Review.id).where(Review.sub_order_id == uuid.UUID(sid)))).scalar_one())
    assert code(await buyer.post(f"/api/reviews/{rid}/helpful", {})) == (400, "own_review")
    assert code(await buyer.post(f"/api/reviews/{rid}/report", {"reason": "spam"})) == (400, "own_review")
    assert (await admin.put("/api/admin/review-settings", {"feature_reviews": False})).status_code == 200
    assert code(await write(buyer)) == (400, "reviews_off")
    assert (await admin.put("/api/admin/review-settings", {"feature_reviews": True})).status_code == 200


async def test_guest_cart_merge_skips_unknown_items_and_refuses_too_many_of_one_item(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    buyer = await login_phone(client, "9500000337", name="Guest Merger")
    a, b = shirt["variants"][0]["id"], phone["variants"][0]["id"]
    r = await buyer.post("/api/cart/merge", {"items": [{"variant_id": a, "qty": 2}, {"variant_id": str(uuid.uuid4()), "qty": 1}, {"variant_id": b, "qty": 10}]})
    assert r.status_code == 200, r.text
    assert sorted(line["qty"] for g in r.json()["groups"] for line in g["lines"]) == [2, 10]
    assert (await buyer.post("/api/cart/merge", {"items": [{"variant_id": b, "qty": 99}]})).status_code == 422
    again = await buyer.post("/api/cart/merge", {"items": [{"variant_id": a, "qty": 2}]})
    assert again.status_code == 200 and len([line for g in again.json()["groups"] for line in g["lines"]]) == 2


async def test_a_cart_holds_50_different_items_and_a_wishlist_200(client, admin, categories):
    from sqlalchemy import text
    from app.db import SessionLocal
    from tests.test_phase2_money import setup
    from tests.conftest import login_phone
    tn, ka, shirt, phone = await setup(client, admin, categories)
    b = await login_phone(client, "9620000701", name="Hoarder")
    uid = b.user["id"]
    vid = shirt["variants"][0]["id"]

    async def fill(sql: str) -> None:  # filler rows only need counting, so the foreign keys are skipped while they are written
        async with SessionLocal() as s:
            await s.execute(text("SET session_replication_role = replica"))
            await s.execute(text(sql), {"u": uid})
            await s.commit()

    await fill("INSERT INTO cart_items (id, user_id, variant_id, qty, created_at, updated_at) SELECT gen_random_uuid(), CAST(:u AS uuid), gen_random_uuid(), 1, now(), now() FROM generate_series(1, 50)")
    assert (await b.post("/api/cart/items", {"variant_id": vid, "qty": 1})).json()["error"]["code"] == "cart_full"
    async with SessionLocal() as s:
        await s.execute(text("DELETE FROM cart_items WHERE id = (SELECT id FROM cart_items WHERE user_id = CAST(:u AS uuid) LIMIT 1)"), {"u": uid})
        await s.commit()
    assert (await b.post("/api/cart/items", {"variant_id": vid, "qty": 1})).status_code == 200
    assert (await b.post("/api/cart/items", {"variant_id": vid, "qty": 2})).status_code == 200  # a line already there can still change

    assert (await b.put(f"/api/wishlist/{shirt['id']}")).status_code == 200
    await fill("INSERT INTO wishlist_items (user_id, product_id, created_at) SELECT CAST(:u AS uuid), gen_random_uuid(), now() FROM generate_series(1, 199)")
    assert (await b.put(f"/api/wishlist/{shirt['id']}")).status_code == 200
    assert (await b.put(f"/api/wishlist/{phone['id']}")).json()["error"]["code"] == "wishlist_full"
