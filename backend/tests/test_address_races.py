"""Editing, deleting and defaulting an address while the customer places an order with it never gives a server error."""
from __future__ import annotations

import asyncio

from tests.conftest import add_address, login_phone
from tests.test_orders import marketplace
from tests.test_phase2_money import key


async def test_address_edit_delete_and_default_while_ordering_never_fail(client, admin, categories):
    tn, ka, shirt, cable = await marketplace(client, admin, categories)
    buyer = await login_phone(client, "9300000188")
    a1 = await add_address(buyer, state="33")
    a2 = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    res = await asyncio.gather(
        buyer.post("/api/orders", {"address_id": a1, "payment_method": "cod", "idempotency_key": key()}),
        buyer.delete(f"/api/addresses/{a1}"),
        buyer.delete(f"/api/addresses/{a1}"),
        buyer.put(f"/api/addresses/{a2}", {"full_name": "Racer One", "phone": "9876500000", "line1": "12 Race Road", "city": "Coimbatore", "state_code": "33", "pincode": "641001", "is_default": True}),
        buyer.put(f"/api/addresses/{a1}", {"full_name": "Racer Two", "phone": "9876500000", "line1": "1 Work Street", "city": "Coimbatore", "state_code": "33", "pincode": "641001", "is_default": True}),
    )
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
