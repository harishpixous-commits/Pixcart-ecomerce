"""Courier (Shiprocket) events arrive late and out of order, and at the same time as the seller and the customer act."""
from __future__ import annotations

import asyncio

from app.config import settings
from tests.test_phase2_platform import buy_and_deliver

HDR = {"x-api-key": "hooktoken"}


async def _hook(client, awb, status, ts):
    return await client.post("/api/webhooks/shiprocket", json={"awb": awb, "current_status": status, "current_timestamp": ts}, headers=HDR)


async def _shipped(client, admin, categories, monkeypatch, phone, awb):
    monkeypatch.setattr(settings, "shiprocket_webhook_token", "hooktoken")
    tn, ka, shirt, ph, buyer, o = await buy_and_deliver(client, admin, categories, phone=phone)
    sub = o["sub_orders"][0]["id"]
    await tn.post(f"/api/seller/orders/{sub}/confirm")
    await tn.post(f"/api/seller/orders/{sub}/pack")
    r = await tn.post(f"/api/seller/orders/{sub}/ship", {"courier_name": "Delhivery", "tracking_number": awb})
    assert r.status_code == 200, r.text
    return tn, buyer, o, sub


async def _status(buyer, order_id):
    return (await buyer.get(f"/api/orders/{order_id}")).json()["sub_orders"][0]["status"]


async def test_a_late_in_transit_or_rto_event_never_undoes_delivered(client, admin, categories, monkeypatch):
    tn, buyer, o, sub = await _shipped(client, admin, categories, monkeypatch, "9600000071", "AWBLATE1")
    assert (await _hook(client, "AWBLATE1", "DELIVERED", "t3")).status_code == 200
    assert await _status(buyer, o["id"]) == "delivered"
    assert (await _hook(client, "AWBLATE1", "IN TRANSIT", "t2")).status_code == 200      # older event, arrives late
    assert (await _hook(client, "AWBLATE1", "RTO DELIVERED", "t4")).status_code == 200    # a wrong return after delivery
    assert await _status(buyer, o["id"]) == "delivered"


async def test_a_late_delivered_event_never_undoes_a_return_to_seller(client, admin, categories, monkeypatch):
    tn, buyer, o, sub = await _shipped(client, admin, categories, monkeypatch, "9600000072", "AWBLATE2")
    assert (await _hook(client, "AWBLATE2", "RTO DELIVERED", "t3")).status_code == 200
    assert await _status(buyer, o["id"]) == "cancelled"
    assert (await _hook(client, "AWBLATE2", "DELIVERED", "t4")).status_code == 200
    assert await _status(buyer, o["id"]) == "cancelled"


async def test_courier_events_and_the_seller_acting_at_once_never_fail(client, admin, categories, monkeypatch):
    tn, buyer, o, sub = await _shipped(client, admin, categories, monkeypatch, "9600000073", "AWBRACE3")
    calls = [tn.post(f"/api/seller/orders/{sub}/deliver"), tn.post(f"/api/seller/orders/{sub}/rto", {"note": "x"})]
    for i in range(3):
        calls += [_hook(client, "AWBRACE3", "DELIVERED", f"d{i}"), _hook(client, "AWBRACE3", "RTO DELIVERED", f"r{i}"), _hook(client, "AWBRACE3", "IN TRANSIT", f"s{i}")]
    rs = await asyncio.gather(*calls, return_exceptions=True)
    assert not [r for r in rs if isinstance(r, Exception) or r.status_code >= 500], [getattr(r, "status_code", r) for r in rs]
    assert await _status(buyer, o["id"]) in ("delivered", "cancelled")
