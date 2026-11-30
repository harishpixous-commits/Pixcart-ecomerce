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


async def test_another_seller_and_another_partner_reach_nothing_more(client, admin, categories):
    from tests.test_delivery import CHENNAI, cod_order, make_zone, ready_partner

    zone_id = await make_zone("Chennai Central", "Chennai", CHENNAI)
    await admin.put("/api/admin/delivery/settings", {"auto_assign": False, "fleet_mode": "zones"})
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    a = await ready_partner(client, admin, "9600001101", "Rider A", zone_id, 13.083, 80.271)
    b = await ready_partner(client, admin, "9600001102", "Rider B", zone_id, 13.083, 80.271)
    buyer, o = await cod_order(client, shirt, "9600001103")
    sid = o["sub_orders"][0]["id"]
    await tn.post(f"/api/seller/orders/{sid}/confirm")
    await tn.post(f"/api/seller/orders/{sid}/ready-for-pickup")
    offered = (await admin.post("/api/admin/delivery/assign", {"sub_order_id": sid, "partner_id": a.partner_id})).json()
    aid = offered["id"]
    whs = (await tn.get("/api/seller/warehouses")).json()
    wid = whs[0]["id"]
    vid = shirt["variants"][0]["id"]
    checks = {
        "trip": await b.get(f"/api/delivery/trips/{aid}"),
        "accept": await b.post(f"/api/delivery/offers/{aid}/accept"),
        "reject": await b.post(f"/api/delivery/offers/{aid}/reject", {"reason": "busy"}),
        "status": await b.post(f"/api/delivery/trips/{aid}/status", {"to": "picked", "code": "123456"}),
        "deliver": await b.post(f"/api/delivery/trips/{aid}/deliver", {"code": "123456"}),
        "fail": await b.post(f"/api/delivery/trips/{aid}/fail", {"reason": "not_available"}),
        "proof": await b.get(f"/api/delivery/trips/{aid}/proof"),
        "warehouse edit": await ka.put(f"/api/seller/warehouses/{wid}", {**{k: whs[0][k] for k in ("code", "name", "line1", "city", "state_code", "pincode")}, "pickup_enabled": True}),
        "stock movements": await ka.get(f"/api/seller/inventory/{vid}/movements"),
        "variant edit": await ka.patch(f"/api/seller/variants/{vid}", {"price_paise": 100}),
    }
    bad = {k: (r.status_code, r.text[:160]) for k, r in checks.items() if not _ok(r)}
    assert not bad, bad
    # partner A still has the offer, seller 1 still owns the warehouse and price
    assert (await a.get(f"/api/delivery/trips/{aid}")).status_code == 200
    assert (await tn.get("/api/seller/warehouses")).json()[0]["pickup_enabled"] == whs[0]["pickup_enabled"]
    assert (await tn.get(f"/api/seller/products/{shirt['id']}")).json()["variants"][0]["price_paise"] != 100
