"""Stock moved between two warehouses in both directions at once, while shoppers order, never deadlocks and never loses a unit."""
from __future__ import annotations

import asyncio
import uuid

from sqlalchemy import func, select

from app.db import SessionLocal
from tests.conftest import add_address, login_phone, valid_gstin
from tests.test_phase2_money import key, setup


async def test_transfers_in_both_directions_while_ordering_never_fail_and_keep_every_unit(client, admin, categories):
    from app.models import InventoryLevel

    tn, _ka, shirt, _phone = await setup(client, admin, categories)  # 10 units in the main warehouse
    vid = shirt["variants"][0]["id"]
    whs = (await tn.post("/api/seller/warehouses", {"code": "BLR1", "name": "Bengaluru hub", "line1": "5 Industrial Area", "city": "Bengaluru",
                                                    "state_code": "29", "pincode": "560058", "gstin": valid_gstin("29", "KOVAI1234K")})).json()
    blr, main = next(w for w in whs if w["code"] == "BLR1"), next(w for w in whs if w["is_default"])
    assert (await tn.post("/api/seller/inventory/transfer", {"variant_id": vid, "from_warehouse_id": main["id"], "to_warehouse_id": blr["id"], "quantity": 4})).status_code == 200
    buyers = [await login_phone(client, f"96000009{i}1", name=f"Mover {i}") for i in range(3)]
    for b in buyers:
        addr = await add_address(b, state="33")
        await b.post("/api/cart/items", {"variant_id": vid, "qty": 1})
        b.addr = addr
    calls = []
    for i in range(3):
        calls.append(tn.post("/api/seller/inventory/transfer", {"variant_id": vid, "from_warehouse_id": main["id"], "to_warehouse_id": blr["id"], "quantity": 1}))
        calls.append(tn.post("/api/seller/inventory/transfer", {"variant_id": vid, "from_warehouse_id": blr["id"], "to_warehouse_id": main["id"], "quantity": 1}))
    calls += [b.post("/api/orders", {"address_id": b.addr, "payment_method": "cod", "idempotency_key": key()}) for b in buyers]
    res = await asyncio.gather(*calls)
    assert all(x.status_code < 500 for x in res), [(x.status_code, x.text[:150]) for x in res]
    placed = sum(x.status_code == 201 for x in res[6:])
    async with SessionLocal() as s:
        total = (await s.execute(select(func.coalesce(func.sum(InventoryLevel.quantity), 0)).where(InventoryLevel.variant_id == uuid.UUID(vid)))).scalar_one()
    assert total == 10 - placed, (total, placed)
