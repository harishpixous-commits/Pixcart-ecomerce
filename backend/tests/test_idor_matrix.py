"""One person's orders, returns, addresses, tickets and invoices, or one seller's packages, are never reachable by another account."""
from __future__ import annotations

from tests.conftest import add_address, login_phone
from tests.test_orders import marketplace
from tests.test_phase2_money import key, ship_and_deliver


async def _world(client, admin, categories):
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    owner = await login_phone(client, "9300001001")
    other = await login_phone(client, "9300001002")
    addr = await add_address(owner, state="33")
    await owner.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    o = (await owner.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})).json()["order"]
    sub = o["sub_orders"][0]["id"]
    await ship_and_deliver(tn, sub)
    item = (await owner.get(f"/api/orders/{o['id']}/returnable")).json()["items"][sub][0]["order_item_id"]
    ret_resp = (await owner.post("/api/returns", {"sub_order_id": sub, "items": [{"order_item_id": item, "qty": 1}], "reason": "size_fit", "refund_upi": "priya@okaxis"}))
    ret = ret_resp.json()["id"]
    tid = (await owner.post("/api/support/tickets", {"category": "delivery", "subject": "Late parcel", "message": "Where is it?"})).json()["id"]
    _world.item = item
    return tn, ka, owner, other, addr, o["id"], sub, ret, tid, shirt


def _ok(r):
    return r.status_code in (403, 404)


async def test_another_customer_reaches_nothing_of_the_owners(client, admin, categories):
    tn, ka, owner, other, addr, oid, sub, ret, tid, shirt = await _world(client, admin, categories)
    checks = {
        "order": await other.get(f"/api/orders/{oid}"),
        "cancel": await other.post(f"/api/orders/{oid}/cancel", {}),
        "returnable": await other.get(f"/api/orders/{oid}/returnable"),
        "invoice": await other.get(f"/api/invoices/{sub}.pdf"),
        "fee invoice": await other.get(f"/api/orders/{oid}/fee-invoice.pdf"),
        "credit note": await other.get(f"/api/credit-notes/{ret}.pdf"),
        "return cancel": await other.post(f"/api/returns/{ret}/cancel"),
        "return on theirs": await other.post("/api/returns", {"sub_order_id": sub, "items": [{"order_item_id": _world.item, "qty": 1}], "reason": "size_fit", "refund_upi": "x@okaxis"}),
        "ticket": await other.get(f"/api/support/tickets/{tid}"),
        "ticket reply": await other.post(f"/api/support/tickets/{tid}/messages", {"body": "hi"}),
        "ticket close": await other.post(f"/api/support/tickets/{tid}/close"),
        "rating": await other.post(f"/api/orders/{oid}/delivery-rating", {"sub_order_id": sub, "rating": 1}),
        "complaint": await other.post(f"/api/orders/{oid}/delivery-complaint", {"sub_order_id": sub, "category": "late", "text": "x"}),
        "address edit": await other.put(f"/api/addresses/{addr}", {"full_name": "Xavier", "phone": "9876500001", "line1": "1 Some Road", "city": "Chennai", "state_code": "33", "pincode": "600028"}),
        "address delete": await other.delete(f"/api/addresses/{addr}"),
    }
    bad = {k: (r.status_code, r.text[:160]) for k, r in checks.items() if not _ok(r)}
    assert not bad, bad
    # the owner's data is untouched
    assert (await owner.get(f"/api/orders/{oid}")).status_code == 200
    assert (await owner.get(f"/api/support/tickets/{tid}")).json()["status"] != "closed"
    lst = (await other.get("/api/orders")).json()
    assert all(x["id"] != oid for x in (lst.get("items") or lst.get("orders") or []))


async def test_another_seller_reaches_nothing_of_the_first_sellers(client, admin, categories):
    tn, ka, owner, other, addr, oid, sub, ret, tid, shirt = await _world(client, admin, categories)
    pid = shirt["id"]
    checks = {
        "order": await ka.get(f"/api/seller/orders/{sub}"),
        "confirm": await ka.post(f"/api/seller/orders/{sub}/confirm"),
        "pack": await ka.post(f"/api/seller/orders/{sub}/pack"),
        "ship": await ka.post(f"/api/seller/orders/{sub}/ship", {"courier_name": "Delhivery", "tracking_number": "TRK123456"}),
        "deliver": await ka.post(f"/api/seller/orders/{sub}/deliver"),
        "reject": await ka.post(f"/api/seller/orders/{sub}/reject", {"reason": "out_of_stock", "note": "no stock here"}),
        "invoice": await ka.get(f"/api/seller/orders/{sub}/invoice.pdf"),
        "return": await ka.post(f"/api/seller/returns/{ret}", {"action": "approve"}),
        "product": await ka.get(f"/api/seller/products/{pid}"),
    }
    bad = {k: (r.status_code, r.text[:160]) for k, r in checks.items() if not _ok(r)}
    assert not bad, bad
    assert (await tn.get(f"/api/seller/orders/{sub}")).status_code == 200
    assert (await tn.get(f"/api/seller/products/{pid}")).status_code == 200
