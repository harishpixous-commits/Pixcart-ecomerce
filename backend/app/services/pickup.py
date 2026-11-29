"""Store pickup (step 2a): which seller packages in the cart could be collected, and from where. Read only.

A seller's warehouse is offered when the marketplace switch is on, the warehouse is active, the seller allowed pickup
there, and it holds enough stock for every line of that seller's package (a package is never split for pickup)."""
from __future__ import annotations

import uuid
from typing import Any

from sqlalchemy import select
from sqlalchemy.ext.asyncio import AsyncSession

from app.models import InventoryLevel, Warehouse
from app.services import growth
from app.services.orders import load_cart


async def options(session: AsyncSession, user_id: uuid.UUID) -> dict[str, Any]:
    if not (await growth.get(session))["store_pickup"]["enabled"]:
        return {"enabled": False, "packages": []}
    lines = await load_cart(session, user_id)
    by_seller: dict[uuid.UUID, list] = {}
    for ln in lines:
        by_seller.setdefault(ln.seller.id, []).append(ln)
    packages = []
    for seller_id, items in by_seller.items():
        whs = (await session.execute(select(Warehouse).where(Warehouse.seller_id == seller_id, Warehouse.is_active.is_(True), Warehouse.pickup_enabled.is_(True)).order_by(Warehouse.is_default.desc(), Warehouse.code))).scalars().all()
        points = []
        for w in whs:
            have = {r.variant_id: r.quantity for r in (await session.execute(select(InventoryLevel).where(InventoryLevel.warehouse_id == w.id, InventoryLevel.variant_id.in_([i.variant.id for i in items])))).scalars()}
            if all(have.get(i.variant.id, 0) >= i.qty for i in items):
                points.append({"warehouse_id": str(w.id), "name": w.name, "line1": w.line1, "line2": w.line2, "city": w.city, "state_code": w.state_code,
                               "pincode": w.pincode, "hours": w.pickup_hours, "contact_phone": w.contact_phone})
        packages.append({"seller_id": str(seller_id), "seller_name": items[0].seller.display_name, "can_pick_up": bool(points), "points": points,
                         "items": [{"variant_id": str(i.variant.id), "title": i.product.title, "qty": i.qty} for i in items]})
    return {"enabled": True, "packages": packages}
