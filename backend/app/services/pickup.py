"""Store pickup (step 2a): which seller packages in the cart could be collected, and from where. Read only.

A seller's warehouse is offered when the marketplace switch is on, the warehouse is active, the seller allowed pickup
there, and it holds enough stock for every line of that seller's package (a package is never split for pickup)."""
from __future__ import annotations

import secrets
import uuid
from typing import Any

from sqlalchemy import select
from sqlalchemy.ext.asyncio import AsyncSession

from app.models import InventoryLevel, Order, SubOrder, User, Warehouse
from app.services import growth
from app.core.errors import ApiError
from app.core.deps import rate_limit
from app.db import utcnow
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


# ----------------------------------------------------------------------------- step 3: ready, handover, overdue


async def point(session: AsyncSession, sub: SubOrder) -> dict[str, Any]:
    """Where and when the customer collects this package."""
    wh = await session.get(Warehouse, sub.warehouse_id) if sub.warehouse_id else None
    if wh is None:
        return {"name": "", "line1": "", "line2": "", "city": "", "pincode": "", "hours": "", "contact_phone": ""}
    return {"name": wh.name, "line1": wh.line1, "line2": wh.line2, "city": wh.city, "pincode": wh.pincode, "hours": wh.pickup_hours, "contact_phone": wh.contact_phone}


async def mark_ready(session: AsyncSession, sub: SubOrder, user: User) -> None:
    """Seller: the package is packed and waiting at the pickup point. Makes the handover code and tells the customer."""
    from app.services.notify import notify
    from app.services.orders import transition

    if sub.status == "confirmed":
        await transition(session, sub, "packed", "seller", "Packed and ready for pickup")
    if sub.status != "packed":
        raise ApiError("Confirm and pack the order before marking it ready for pickup", "invalid_status")
    if sub.ready_for_pickup_at is not None:
        raise ApiError("This order is already marked ready for pickup", "already_ready")
    sub.ready_for_pickup_at = utcnow()
    sub.delivery_otp = f"{secrets.randbelow(1_000_000):06d}"  # the customer's handover code
    order = await session.get(Order, sub.order_id)
    where = await point(session, sub)
    await notify(session, "pickup_ready", await session.get(User, order.user_id),
                 {"order_number": order.number, "code": sub.delivery_otp, "place": ", ".join(x for x in (where["name"], where["line1"], where["city"]) if x),
                  "hours": where["hours"] or "store hours"}, link=f"/orders/{order.id}")


async def handover(session: AsyncSession, sub: SubOrder, code: str) -> None:
    """Seller: the customer is at the counter and gives the code. The package is then delivered."""
    from app.services.orders import transition

    if sub.status != "packed" or sub.ready_for_pickup_at is None:
        raise ApiError("Mark the order ready for pickup first", "not_ready")
    # a guessed code is six digits: at most 6 tries per package in 15 minutes, counted before the code is compared and kept even when it is wrong
    await rate_limit(session, f"pickup-code:{sub.id}", limit=6, window_seconds=900)
    if not code.strip() or not secrets.compare_digest(code.strip(), sub.delivery_otp):
        await session.commit()
        raise ApiError("That code does not match. Ask the customer for the code on their order page.", "wrong_code")
    await transition(session, sub, "shipped", "seller", "Handed over at the pickup point", announce=False)
    await transition(session, sub, "delivered", "seller", "Collected by the customer with the handover code")


async def hold_days(session: AsyncSession) -> int:
    return int((await growth.get(session))["store_pickup"]["hold_days"])


async def extend_hold(session: AsyncSession, sub: SubOrder, days: int) -> None:
    """Seller: gives the customer more days to collect. Once per package, at most hold_days extra, while the package is still waiting and
    inside its hold. The hold clock moves forward (ready_for_pickup_at), the "collect it soon" note can go out again, the customer is told."""
    from datetime import timedelta

    from app.services.delivery import IST
    from app.services.notify import notify

    cfg = (await growth.get(session))["store_pickup"]
    hold = timedelta(days=int(cfg["hold_days"]))
    if sub.status != "packed" or sub.ready_for_pickup_at is None:
        raise ApiError("Only a package that is ready and waiting at the pickup point can be extended", "not_ready")
    if sub.pickup_extended_at is not None:
        raise ApiError("This package was already extended once", "already_extended")
    if days < 1 or days > int(cfg["hold_days"]):
        raise ApiError(f"Extend by 1 to {int(cfg['hold_days'])} days", "bad_days")
    if sub.ready_for_pickup_at + hold <= utcnow():
        raise ApiError("The hold already ended, so this package can no longer be extended", "hold_over")
    sub.ready_for_pickup_at = sub.ready_for_pickup_at + timedelta(days=days)
    sub.pickup_extended_at = utcnow()
    sub.pickup_reminded_at = None
    order = await session.get(Order, sub.order_id)
    user = await session.get(User, order.user_id)
    if user is not None:
        await notify(session, "pickup_hold_extended", user, {"order_number": order.number, "until": (sub.ready_for_pickup_at + hold).astimezone(IST).strftime("%d %b"),
                     "code": sub.delivery_otp}, link=f"/orders/{order.id}")


async def remind_uncollected(session: AsyncSession) -> int:
    """Job: one in-app note, once per package, when a pickup package has reminder_days (Admin > Growth > Store pickup, 0 = off) or fewer
    days left before the hold ends. Runs before the cancel sweep, so a package already past the hold gets no note, only the cancel."""
    from datetime import timedelta

    from app.services.delivery import IST
    from app.services.notify import notify

    cfg = (await growth.get(session))["store_pickup"]
    lead = int(cfg["reminder_days"])
    if lead <= 0:
        return 0
    hold = timedelta(days=int(cfg["hold_days"]))
    now = utcnow()
    rows = (await session.execute(select(SubOrder, Order.user_id).join(Order, Order.id == SubOrder.order_id).where(
        SubOrder.is_pickup.is_(True), SubOrder.status == "packed", SubOrder.ready_for_pickup_at.is_not(None), SubOrder.pickup_reminded_at.is_(None),
        SubOrder.ready_for_pickup_at + hold - timedelta(days=lead) <= now, SubOrder.ready_for_pickup_at + hold > now,
    ).order_by(SubOrder.ready_for_pickup_at).limit(100))).all()
    sent = 0
    for sub, user_id in rows:
        sub.pickup_reminded_at = now  # once
        order = await session.get(Order, sub.order_id)
        user = await session.get(User, user_id)
        if order is None or user is None:
            continue
        where = await point(session, sub)
        until = (sub.ready_for_pickup_at + hold).astimezone(IST).strftime("%d %b")
        await notify(session, "pickup_hold_reminder", user, {"order_number": order.number, "code": sub.delivery_otp, "until": until,
                     "place": ", ".join(x for x in (where["name"], where["line1"], where["city"]) if x), "hours": where["hours"] or "store hours"}, link=f"/orders/{order.id}")
        sent += 1
    await session.commit()
    return sent


async def cancel_uncollected(session: AsyncSession) -> int:
    """Job: a pickup package that has waited at the counter longer than the hold days is cancelled by the system (stock goes back, a paid
    order is refunded). Same lock order as every cancel: the order, then the package, the status read again under the lock."""
    from datetime import timedelta

    from app.core.errors import Conflict
    from app.services.orders import cancel_sub_order, lock_sub

    cutoff = utcnow() - timedelta(days=await hold_days(session))
    ids = list((await session.execute(select(SubOrder.id).where(
        SubOrder.is_pickup.is_(True), SubOrder.status == "packed", SubOrder.ready_for_pickup_at.is_not(None), SubOrder.ready_for_pickup_at < cutoff,
    ).order_by(SubOrder.ready_for_pickup_at).limit(50))).scalars())
    done = 0
    for sub_id in ids:
        sub = await lock_sub(session, sub_id)
        if sub is not None and sub.is_pickup and sub.status == "packed" and sub.ready_for_pickup_at is not None and sub.ready_for_pickup_at < cutoff:
            try:
                await cancel_sub_order(session, sub, actor="system", reason="The order was not collected from the pickup point in time")
                done += 1
            except Conflict:
                pass
        await session.commit()
    return done
