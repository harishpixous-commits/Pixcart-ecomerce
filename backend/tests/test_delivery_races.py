"""Delivery fleet taps at once: the same offer accepted twice, delivered twice, two weekly payout runs, staff and partner delivering together."""
from __future__ import annotations

import asyncio
from datetime import date

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import DeliveryAssignment
from tests.conftest import png_bytes
from tests.test_delivery import CHENNAI, cod_order, make_zone, ready_partner
from tests.test_phase2_money import setup


async def test_fleet_double_taps_give_one_accept_one_delivery_one_payout(client, admin, categories):
    zone_id = await make_zone("Chennai Central", "Chennai", CHENNAI)
    await admin.put("/api/admin/delivery/settings", {"auto_assign": False, "fleet_mode": "zones"})
    tn, ka, shirt, _ = await setup(client, admin, categories)
    rider = await ready_partner(client, admin, "9600000801", "Race Rider", zone_id, 13.0830, 80.2710)
    buyer, o = await cod_order(client, shirt, "9600000802")
    sub_id = o["sub_orders"][0]["id"]
    assert (await tn.post(f"/api/seller/orders/{sub_id}/confirm")).status_code == 200
    await tn.post(f"/api/seller/orders/{sub_id}/pack")
    code = (await tn.post(f"/api/seller/orders/{sub_id}/ready-for-pickup")).json()["fleet"]["pickup_code"]

    # the same package offered twice at once: one live assignment
    offers = await asyncio.gather(*[admin.post("/api/admin/delivery/assign", {"sub_order_id": sub_id, "partner_id": rider.partner_id}) for _ in range(3)])
    assert all(x.status_code < 500 for x in offers), [(x.status_code, x.text[:120]) for x in offers]
    async with SessionLocal() as s:
        live = (await s.execute(select(func.count()).select_from(DeliveryAssignment).where(DeliveryAssignment.sub_order_id == sub_id, DeliveryAssignment.status.in_(("offered", "accepted", "at_store", "picked", "on_the_way", "reached"))))).scalar_one()
    assert live == 1, live
    aid = next(x.json()["id"] for x in offers if x.status_code in (200, 201))

    acc = await asyncio.gather(*[rider.post(f"/api/delivery/offers/{aid}/accept") for _ in range(3)])
    assert all(x.status_code < 500 for x in acc), [(x.status_code, x.text[:120]) for x in acc]
    assert sum(1 for x in acc if x.status_code == 200 and x.json().get("status") == "accepted") >= 1

    trip = f"/api/delivery/trips/{aid}"
    await rider.post(f"{trip}/status", {"to": "at_store", "lat": 13.0827, "lng": 80.2707})
    picked = await asyncio.gather(*[rider.post(f"{trip}/status", {"to": "picked", "code": code, "lat": 13.0827, "lng": 80.2707}) for _ in range(3)])
    assert all(x.status_code < 500 for x in picked), [(x.status_code, x.text[:120]) for x in picked]
    otp = (await buyer.get(f"/api/orders/{o['id']}")).json()["fleet"][sub_id]["otp"]
    await rider.post(f"{trip}/status", {"to": "on_the_way"})
    await rider.post(f"{trip}/status", {"to": "reached"})

    def deliver():
        return client.post(f"{trip}/deliver", headers=rider.h(), data={"otp": otp, "cod_collected": "100000", "cod_method": "cash"}, files={"photo": ("door.png", png_bytes(), "image/png")})

    done = await asyncio.gather(deliver(), deliver(), deliver(), admin.post(f"/api/admin/sub-orders/{sub_id}/deliver"))
    assert all(x.status_code < 500 for x in done), [(x.status_code, x.text[:120]) for x in done]
    e = (await rider.get("/api/delivery/earnings")).json()
    assert e["today"]["trips"] == 1 and e["today"]["earned"] == 3000 and e["cash_in_hand"] == 100000, e

    gens = await asyncio.gather(*[admin.post("/api/admin/delivery/payouts/generate", {"week_start": date.today().isoformat()}) for _ in range(3)])
    assert all(x.status_code < 500 for x in gens), [(x.status_code, x.text[:120]) for x in gens]
    assert sum(x.json().get("created", 0) for x in gens if x.status_code == 200) == 1, [x.text[:100] for x in gens]
    pays = (await admin.get("/api/admin/delivery/payouts")).json()
    assert len(pays["items"]) == 1 and pays["pending_total"] == 3000


async def test_partner_fail_trip_cancel_package_cancel_and_deliver_at_once(client, admin, categories):
    zone_id = await make_zone("Chennai Central", "Chennai", CHENNAI)
    await admin.put("/api/admin/delivery/settings", {"auto_assign": False, "fleet_mode": "zones"})
    tn, ka, shirt, _ = await setup(client, admin, categories)
    rider = await ready_partner(client, admin, "9600000811", "Race Rider Two", zone_id, 13.0830, 80.2710)
    buyer, o = await cod_order(client, shirt, "9600000812")
    sub_id = o["sub_orders"][0]["id"]
    assert (await tn.post(f"/api/seller/orders/{sub_id}/confirm")).status_code == 200
    await tn.post(f"/api/seller/orders/{sub_id}/pack")
    code = (await tn.post(f"/api/seller/orders/{sub_id}/ready-for-pickup")).json()["fleet"]["pickup_code"]
    a = (await admin.post("/api/admin/delivery/assign", {"sub_order_id": sub_id, "partner_id": rider.partner_id})).json()
    aid = a["id"]
    assert (await rider.post(f"/api/delivery/offers/{aid}/accept")).status_code == 200
    trip = f"/api/delivery/trips/{aid}"
    await rider.post(f"{trip}/status", {"to": "at_store", "lat": 13.0827, "lng": 80.2707})
    assert (await rider.post(f"{trip}/status", {"to": "picked", "code": code, "lat": 13.0827, "lng": 80.2707})).status_code == 200
    await rider.post(f"{trip}/status", {"to": "on_the_way"})
    res = await asyncio.gather(
        rider.post(f"{trip}/fail", {"reason": "not_available", "note": "Nobody opened"}),
        rider.post(f"{trip}/fail", {"reason": "not_available", "note": "Nobody opened"}),
        admin.post(f"/api/admin/delivery/assignments/{aid}/cancel", {"reason": "Partner unreachable"}),
        admin.post(f"/api/admin/sub-orders/{sub_id}/cancel", {"reason": "Customer asked to cancel"}),
        admin.post(f"/api/admin/sub-orders/{sub_id}/deliver"),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:120]) for x in res]


async def test_return_pickup_customer_cancel_and_seller_receive_at_once(client, admin, categories):
    zone_id = await make_zone("Chennai Central", "Chennai", CHENNAI)
    await admin.put("/api/admin/delivery/settings", {"auto_assign": True, "fleet_mode": "zones", "return_pickups": True})
    tn, _ka, shirt, _ = await setup(client, admin, categories)
    rider = await ready_partner(client, admin, "9600000831", "Return Racer", zone_id, 13.083, 80.271)
    buyer, o = await cod_order(client, shirt, "9600000832")
    sid = o["sub_orders"][0]["id"]
    await tn.post(f"/api/seller/orders/{sid}/confirm")
    await tn.post(f"/api/seller/orders/{sid}/ready-for-pickup")
    offer = (await rider.get("/api/delivery/feed")).json()["offers"][0]
    assert (await rider.post(f"/api/delivery/offers/{offer['id']}/accept")).status_code == 200
    seller_code = (await tn.get(f"/api/seller/orders/{sid}")).json()["fleet"]["pickup_code"]
    trip = f"/api/delivery/trips/{offer['id']}"
    assert (await rider.post(f"{trip}/status", {"to": "picked", "code": seller_code})).status_code == 200
    otp = (await buyer.get(f"/api/orders/{o['id']}")).json()["fleet"][sid]["otp"]
    done = await client.post(f"{trip}/deliver", headers=rider.h(), data={"otp": otp, "cod_collected": str(offer["cod_amount"]), "cod_method": "cash"},
                             files={"photo": ("door.png", png_bytes(), "image/png")})
    assert done.status_code == 200, done.text
    item_id = (await buyer.get(f"/api/orders/{o['id']}/returnable")).json()["items"][sid][0]["order_item_id"]
    r = await buyer.post("/api/returns", {"sub_order_id": sid, "items": [{"order_item_id": item_id, "qty": 1}], "reason": "size_fit", "refund_upi": "priya@okaxis"})
    rid = r.json()["id"]
    assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "approve"})).status_code == 200
    pickup_code = (await buyer.get(f"/api/orders/{o['id']}/returnable")).json()["returns"][0]["fleet_pickup"]["code"]
    pid = (await rider.get("/api/delivery/feed")).json()["offers"][0]["id"]
    assert (await rider.post(f"/api/delivery/offers/{pid}/accept")).status_code == 200
    ptrip = f"/api/delivery/trips/{pid}"
    assert (await rider.post(f"{ptrip}/status", {"to": "reached"})).status_code == 200
    res = await asyncio.gather(
        rider.post(f"{ptrip}/status", {"to": "picked", "code": pickup_code}),
        buyer.post(f"/api/returns/{rid}/cancel"),
        tn.post(f"/api/seller/returns/{rid}", {"action": "received"}),
        tn.post(f"/api/seller/returns/{rid}", {"action": "received"}),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:200]) for x in res]
    async with SessionLocal() as s:
        from app.models import ReturnRequest, Refund
        ret = (await s.execute(select(ReturnRequest).where(ReturnRequest.id == rid))).scalar_one()
        refunds = (await s.execute(select(func.count()).select_from(Refund).where(Refund.sub_order_id == sid))).scalar_one()
    assert ret.status in ("cancelled", "picked_up", "received")
    assert refunds <= 1


async def test_offer_expiry_sweeps_and_partner_accepts_at_once_never_fail(client, admin, categories):
    from datetime import timedelta

    from sqlalchemy import update

    from app.db import utcnow
    from app.services import fleet

    zone_id = await make_zone("Chennai Central", "Chennai", CHENNAI)
    await admin.put("/api/admin/delivery/settings", {"auto_assign": False, "fleet_mode": "zones"})
    tn, _ka, shirt, _ = await setup(client, admin, categories)
    jobs = []
    for i in range(4):
        rider = await ready_partner(client, admin, f"96000009{i}1", f"Sweep Rider {i}", zone_id, 13.0830, 80.2710)
        buyer, o = await cod_order(client, shirt, f"96000009{i}2")
        sub_id = o["sub_orders"][0]["id"]
        await tn.post(f"/api/seller/orders/{sub_id}/confirm")
        await tn.post(f"/api/seller/orders/{sub_id}/pack")
        await tn.post(f"/api/seller/orders/{sub_id}/ready-for-pickup")
        a = (await admin.post("/api/admin/delivery/assign", {"sub_order_id": sub_id, "partner_id": rider.partner_id})).json()
        jobs.append((rider, a["id"]))
    async with SessionLocal() as s:
        await s.execute(update(DeliveryAssignment).where(DeliveryAssignment.status == "offered").values(expires_at=utcnow() - timedelta(minutes=1)))
        await s.commit()

    async def sweep():
        try:
            async with SessionLocal() as s:
                await fleet.sweep(s)
                await s.commit()
            return "ok"
        except Exception as exc:  # noqa: BLE001
            return repr(exc)[:200]

    res = await asyncio.gather(sweep(), sweep(), *[r.post(f"/api/delivery/offers/{aid}/accept") for r, aid in jobs])
    bad = [x if isinstance(x, str) else (x.status_code, x.text[:150]) for x in res if (x != "ok" if isinstance(x, str) else x.status_code >= 500)]
    assert not bad, bad


async def test_return_received_on_one_package_and_customer_cancel_of_another_at_once_never_fail(client, admin, categories):
    from tests.test_orders import add_address, key, marketplace
    from tests.test_phase2_money import ship_and_deliver
    from tests.conftest import login_phone

    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    buyer = await login_phone(client, "9600000841")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    await buyer.post("/api/cart/items", {"variant_id": cable["variants"][0]["id"], "qty": 1})
    order = (await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})).json()["order"]
    subs = {s["seller"]["name"]: s["id"] for s in (await admin.get(f"/api/admin/orders/{order['id']}")).json()["sub_orders"]}
    tn_sub, ka_sub = subs["Chennai Silks"], subs["Bengaluru Gadgets"]
    await ship_and_deliver(tn, tn_sub)
    item_id = (await buyer.get(f"/api/orders/{order['id']}/returnable")).json()["items"][tn_sub][0]["order_item_id"]
    r = await buyer.post("/api/returns", {"sub_order_id": tn_sub, "items": [{"order_item_id": item_id, "qty": 1}], "reason": "size_fit", "refund_upi": "priya@okaxis"})
    assert r.status_code == 201, r.text
    rid = r.json()["id"]
    assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "approve"})).status_code == 200
    assert (await tn.post(f"/api/seller/returns/{rid}", {"action": "picked_up", "courier": "DTDC", "tracking": "R123"})).status_code == 200
    res = await asyncio.gather(
        tn.post(f"/api/seller/returns/{rid}", {"action": "received"}),
        buyer.post(f"/api/orders/{order['id']}/cancel", {"sub_order_id": ka_sub, "reason": "Changed my mind"}),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
