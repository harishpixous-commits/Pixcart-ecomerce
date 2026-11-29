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
from app.core.errors import ApiError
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


async def chosen_points(session: AsyncSession, lines: list, pickup: dict[str, str] | None) -> dict[uuid.UUID, Warehouse]:
    """Check the shopper's pickup choices (seller id -> warehouse id) against the same rules as ``options``.
    Returns seller id -> warehouse. Anything that does not qualify is refused, never quietly turned into delivery."""
    if not pickup:
        return {}
    if not (await growth.get(session))["store_pickup"]["enabled"]:
        raise ApiError("Store pickup is not available right now", "pickup_off")
    out: dict[uuid.UUID, Warehouse] = {}
    for seller_key, wh_key in pickup.items():
        try:
            seller_id, wh_id = uuid.UUID(str(seller_key)), uuid.UUID(str(wh_key))
        except ValueError as exc:
            raise ApiError("Choose a pickup point from the list", "pickup_invalid") from exc
        items = [ln for ln in lines if ln.seller.id == seller_id]
        wh = (await session.execute(select(Warehouse).where(Warehouse.id == wh_id, Warehouse.seller_id == seller_id, Warehouse.is_active.is_(True), Warehouse.pickup_enabled.is_(True)))).scalar_one_or_none()
        if not items or wh is None:
            raise ApiError("That pickup point is not available", "pickup_invalid")
        have = {r.variant_id: r.quantity for r in (await session.execute(select(InventoryLevel).where(InventoryLevel.warehouse_id == wh.id, InventoryLevel.variant_id.in_([i.variant.id for i in items])))).scalars()}
        if not all(have.get(i.variant.id, 0) >= i.qty for i in items):
            raise ApiError("That pickup point does not have everything in stock", "pickup_no_stock")
        out[seller_id] = wh
    return out
