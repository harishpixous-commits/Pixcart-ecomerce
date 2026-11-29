"""Loyalty points (Admin -> Growth -> Loyalty points). Off by default.

Points are earned once per delivered package: ``points_per_100`` for every full 100 rupees of goods (items total,
before shipping and fees). Balance = sum of the ledger. Tiers follow lifetime earned points."""
from __future__ import annotations

import uuid

from sqlalchemy import func, select
from sqlalchemy.ext.asyncio import AsyncSession

from app.db import utcnow
from app.core.errors import ApiError
from app.models import Coupon, LoyaltyEntry, SubOrder, User
from app.services import growth


def tier_for(cfg: dict, lifetime: int) -> str:
    if cfg["tier_gold_points"] and lifetime >= cfg["tier_gold_points"]:
        return "gold"
    if cfg["tier_silver_points"] and lifetime >= cfg["tier_silver_points"]:
        return "silver"
    return "member"


def bonus_percent(cfg: dict, tier: str) -> int:
    """Extra points a tier earns on top of the normal rate (Admin -> Growth -> Loyalty). 0 for members and while unset."""
    return {"silver": cfg["silver_bonus_percent"], "gold": cfg["gold_bonus_percent"]}.get(tier, 0)


async def earn_for_delivery(session: AsyncSession, sub: SubOrder, user_id: uuid.UUID) -> int:
    """Credits the points for a delivered package (once). Returns the points credited (0 when off or already done)."""
    cfg = (await growth.get(session))["loyalty"]
    if not cfg["enabled"] or not cfg["points_per_100"]:
        return 0
    points = (sub.items_total // 10000) * cfg["points_per_100"]
    if points <= 0:
        return 0
    done = (await session.execute(select(LoyaltyEntry.id).where(LoyaltyEntry.sub_order_id == sub.id, LoyaltyEntry.kind == "earn"))).first()
    if done:
        return 0
    lifetime = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.points > 0))).scalar_one()
    bonus = bonus_percent(cfg, tier_for(cfg, int(lifetime)))
    points = points * (100 + bonus) // 100
    note = f"Delivered package {sub.number}" + (f" (+{bonus}% tier bonus)" if bonus else "")
    if cfg["first_order_points"] and not (await session.execute(select(LoyaltyEntry.id).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.kind == "earn"))).first():
        points += cfg["first_order_points"]  # the member's first delivered package
        note += f" (+{cfg['first_order_points']} first order bonus)"
    session.add(LoyaltyEntry(user_id=user_id, sub_order_id=sub.id, kind="earn", points=points, note=note, created_at=utcnow()))
    await session.flush()
    return points


async def reverse_for_return(session: AsyncSession, sub: SubOrder, user_id: uuid.UUID) -> int:
    """Takes back the share of a package's earned points that matches what has been returned (call after sub.returned_total
    is updated). Safe to call again: only the not-yet-reversed part is taken. Never takes the balance below zero (points already
    spent stay spent). Returns the points taken."""
    earned = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.sub_order_id == sub.id, LoyaltyEntry.kind == "earn"))).scalar_one()
    if not earned or not sub.items_total:
        return 0
    target = (int(earned) * min(sub.returned_total, sub.items_total)) // sub.items_total
    prefix = f"Returned items, package {sub.number}"
    done = (await session.execute(select(func.coalesce(func.sum(-LoyaltyEntry.points), 0)).where(
        LoyaltyEntry.user_id == user_id, LoyaltyEntry.kind == "reverse", LoyaltyEntry.note.like(prefix + "%")))).scalar_one()
    balance = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id))).scalar_one()
    take = min(target - int(done), int(balance))
    if take <= 0:
        return 0
    session.add(LoyaltyEntry(user_id=user_id, kind="reverse", points=-take, note=prefix, created_at=utcnow()))
    await session.flush()
    return take


REDEEM_DAYS = 30
CODE_PREFIX = "LP"


async def redeem(session: AsyncSession, user_id: uuid.UUID, points: int) -> dict:
    """Turns points into a single-use platform-funded coupon (flat amount), applied at checkout like any coupon so every
    existing discount rule (per-line split, seller/platform funding, refunds, cancellations) stays the same.
    The coupon needs a cart of at least discount / max_redeem_percent. Unused after 30 days: the points come back."""
    import secrets
    from datetime import timedelta

    cfg = (await growth.get(session))["loyalty"]
    if not cfg["enabled"]:
        raise ApiError("Loyalty points are not available right now.", "loyalty_off", 400)
    if points < cfg["min_redeem_points"]:
        raise ApiError(f"Redeem at least {cfg['min_redeem_points']} points at a time.", "below_minimum", 400)
    # one redemption per member at a time: five taps at once each saw the full balance and gave five coupons for three hundred points
    await session.execute(select(User.id).where(User.id == user_id).with_for_update())
    await restore_expired(session, user_id)
    balance = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id))).scalar_one()
    if points > int(balance):
        raise ApiError("You do not have that many points.", "balance_too_low", 400)
    discount = points * cfg["point_value_paise"]
    min_order = -(-discount * 100 // cfg["max_redeem_percent"])
    now = utcnow()
    code = CODE_PREFIX + secrets.token_hex(4).upper()
    session.add(Coupon(code=code, description="Loyalty points", kind="flat", value=discount, min_order_paise=min_order, ends_at=now + timedelta(days=REDEEM_DAYS),
                       usage_limit=1, per_user_limit=1, funded_by="platform", is_active=True, show_on_checkout=False, only_user_id=user_id))
    session.add(LoyaltyEntry(user_id=user_id, kind="redeem", points=-points, note=f"Redeemed for coupon {code}", created_at=now))
    await session.flush()
    return {"code": code, "discount_paise": discount, "min_order_paise": min_order, "valid_days": REDEEM_DAYS, "balance": int(balance) - points}


async def restore_expired(session: AsyncSession, user_id: uuid.UUID) -> int:
    """Gives back the points of a redeemed coupon that ran out unused (once per coupon)."""
    now = utcnow()
    rows = (await session.execute(select(LoyaltyEntry).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.kind == "redeem"))).scalars().all()
    back = 0
    for r in rows:
        code = r.note.rsplit(" ", 1)[-1]
        if not code.startswith(CODE_PREFIX):
            continue
        done = (await session.execute(select(LoyaltyEntry.id).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.kind == "reverse", LoyaltyEntry.note == f"Coupon {code} expired unused"))).first()
        cp = (await session.execute(select(Coupon).where(Coupon.code == code))).scalar_one_or_none()
        if done or cp is None or cp.used_count > 0 or cp.ends_at is None or cp.ends_at > now:
            continue
        session.add(LoyaltyEntry(user_id=user_id, kind="reverse", points=-r.points, note=f"Coupon {code} expired unused", created_at=now))
        back += -r.points
    back += await expire_old(session, user_id)
    if back:
        await session.flush()
    return back


EXPIRY_WARN_DAYS = 30


async def _lapsing(session: AsyncSession, user_id: uuid.UUID, cutoff) -> int:
    """Points earned on or before the cut-off that the member has not spent (oldest points are spent first), never more than the balance."""
    old = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.points > 0, LoyaltyEntry.created_at <= cutoff))).scalar_one()
    spent = (await session.execute(select(func.coalesce(func.sum(-LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.points < 0))).scalar_one()
    balance = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id))).scalar_one()
    return max(0, min(int(balance), int(old) - int(spent)))


async def expiring_soon(session: AsyncSession, user_id: uuid.UUID, cfg: dict) -> int:
    """Points that lapse within the next EXPIRY_WARN_DAYS days (0 when expiry is off), so the Rewards page can warn the member."""
    from datetime import timedelta

    if not cfg["enabled"] or not cfg["expiry_days"]:
        return 0
    return await _lapsing(session, user_id, utcnow() - timedelta(days=cfg["expiry_days"]) + timedelta(days=EXPIRY_WARN_DAYS))


async def expire_old(session: AsyncSession, user_id: uuid.UUID) -> int:
    """Points not used within expiry_days lapse (Admin -> Growth -> Loyalty, 0 = never). Oldest points are spent first, so what
    lapses is what was earned before the cut-off minus everything the member has spent or lost since. One negative row; the
    next call finds nothing left to lapse. Returns the points that lapsed."""
    from datetime import timedelta

    cfg = (await growth.get(session))["loyalty"]
    if not cfg["enabled"] or not cfg["expiry_days"]:
        return 0
    cutoff = utcnow() - timedelta(days=cfg["expiry_days"])
    old = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.points > 0, LoyaltyEntry.created_at <= cutoff))).scalar_one()
    spent = (await session.execute(select(func.coalesce(func.sum(-LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.points < 0))).scalar_one()
    balance = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id))).scalar_one()
    lapse = min(int(balance), max(0, int(old) - int(spent)))
    if lapse <= 0:
        return 0
    session.add(LoyaltyEntry(user_id=user_id, kind="reverse", points=-lapse, note=f"Points expired (not used within {cfg['expiry_days']} days)", created_at=utcnow()))
    return lapse


async def award_review(session: AsyncSession, review) -> int:
    """Points for a published review of a package the member received (Admin -> Growth -> Loyalty: review_points, 0 = off).
    Once per delivered package (the ledger allows one 'adjust' per package), and only for a review of at least review_min_chars.
    Returns the points given."""
    cfg = (await growth.get(session))["loyalty"]
    if not cfg["enabled"] or not cfg["review_points"] or review.status != "published" or not review.verified or review.sub_order_id is None:
        return 0
    if len((review.body or "").strip()) < cfg["review_min_chars"]:
        return 0
    if (await session.execute(select(LoyaltyEntry.id).where(LoyaltyEntry.sub_order_id == review.sub_order_id, LoyaltyEntry.kind == "adjust"))).first():
        return 0
    from app.models import Product

    product = await session.get(Product, review.product_id)
    session.add(LoyaltyEntry(user_id=review.user_id, sub_order_id=review.sub_order_id, kind="adjust", points=cfg["review_points"],
                             note=f"Review bonus: {product.title if product else 'product'}"[:200], created_at=utcnow()))
    await session.flush()
    return cfg["review_points"]


async def take_back_review(session: AsyncSession, review) -> int:
    """Takes back the bonus of a review staff hid (once; never below a zero balance). Returns the points taken."""
    if review.sub_order_id is None:
        return 0
    given = (await session.execute(select(LoyaltyEntry).where(LoyaltyEntry.sub_order_id == review.sub_order_id, LoyaltyEntry.kind == "adjust", LoyaltyEntry.note.like("Review bonus%")))).scalar_one_or_none()
    if given is None or given.user_id != review.user_id or given.points <= 0:
        return 0
    if (await session.execute(select(LoyaltyEntry.id).where(LoyaltyEntry.sub_order_id == review.sub_order_id, LoyaltyEntry.kind == "reverse"))).first():
        return 0
    balance = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == review.user_id))).scalar_one()
    take = min(given.points, int(balance))
    if take <= 0:
        return 0
    session.add(LoyaltyEntry(user_id=review.user_id, sub_order_id=review.sub_order_id, kind="reverse", points=-take, note="Review bonus taken back (review hidden)", created_at=utcnow()))
    await session.flush()
    return take


def tier_free_delivery(cfg: dict, tier: str) -> bool:
    """Whether this tier carries free delivery (gold keeps what silver gets)."""
    return (tier == "gold" and bool(cfg["gold_free_delivery"] or cfg["silver_free_delivery"])) or (tier == "silver" and bool(cfg["silver_free_delivery"]))


async def free_delivery(session: AsyncSession, user_id: uuid.UUID) -> bool:
    """True when the member's tier carries free delivery (Admin -> Growth -> Loyalty: silver/gold free delivery). Off by default."""
    cfg = (await growth.get(session))["loyalty"]
    if not cfg["enabled"] or not (cfg["silver_free_delivery"] or cfg["gold_free_delivery"]):
        return False
    lifetime = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.points > 0))).scalar_one()
    tier = tier_for(cfg, int(lifetime))
    return tier_free_delivery(cfg, tier)


async def summary(session: AsyncSession, user_id: uuid.UUID) -> dict:
    await restore_expired(session, user_id)
    cfg = (await growth.get(session))["loyalty"]
    balance = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id))).scalar_one()
    lifetime = (await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.user_id == user_id, LoyaltyEntry.points > 0))).scalar_one()
    rows = (await session.execute(select(LoyaltyEntry).where(LoyaltyEntry.user_id == user_id).order_by(LoyaltyEntry.created_at.desc()).limit(50))).scalars().all()
    return {
        "enabled": cfg["enabled"], "balance": int(balance), "lifetime": int(lifetime), "tier": tier_for(cfg, int(lifetime)), "bonus_percent": bonus_percent(cfg, tier_for(cfg, int(lifetime))),
        "review_points": cfg["review_points"], "first_order_points": cfg["first_order_points"] if int(lifetime) == 0 else 0,  # ways to earn the member can still use
        "free_delivery": bool(cfg["enabled"]) and tier_free_delivery(cfg, tier_for(cfg, int(lifetime))),
        "value_paise": int(balance) * cfg["point_value_paise"],
        "expiring_soon": await expiring_soon(session, user_id, cfg), "expiring_days": EXPIRY_WARN_DAYS,  # points that lapse within that many days
        "history": [{"kind": r.kind, "points": r.points, "note": r.note, "at": r.created_at.isoformat()} for r in rows],
    }


async def send_expiry_reminders(session: AsyncSession, batch: int = 200) -> int:
    """One in-app note and email per member whose points lapse within EXPIRY_WARN_DAYS (Admin -> Growth -> Loyalty: expiry_reminder,
    off by default). Not sent again while the last one is less than that many days old. Returns the notes sent."""
    from datetime import timedelta

    from app.models import Notification, User
    from app.services.notify import notify

    cfg = (await growth.get(session))["loyalty"]
    if not cfg["enabled"] or not cfg["expiry_days"] or not cfg["expiry_reminder"]:
        return 0
    now = utcnow()
    soon = now - timedelta(days=cfg["expiry_days"]) + timedelta(days=EXPIRY_WARN_DAYS)
    user_ids = (await session.execute(select(LoyaltyEntry.user_id).where(LoyaltyEntry.points > 0, LoyaltyEntry.created_at <= soon).distinct().limit(batch))).scalars().all()
    sent = 0
    for uid in user_ids:
        points = await expiring_soon(session, uid, cfg)
        if points <= 0:
            continue
        recent = (await session.execute(select(Notification.id).where(Notification.user_id == uid, Notification.event == "points_expiring", Notification.channel == "inapp",
                                                                      Notification.created_at > now - timedelta(days=EXPIRY_WARN_DAYS)).limit(1))).first()
        user = await session.get(User, uid)
        if recent or user is None:
            continue
        await notify(session, "points_expiring", user, {"points": str(points), "days": str(EXPIRY_WARN_DAYS)}, link="/rewards", channels=("inapp", "email"))
        sent += 1
    await session.flush()
    return sent


async def overview(session: AsyncSession) -> dict:
    """The programme at a glance for Admin -> Growth -> Loyalty: points members hold (what the shop owes in rewards), and the last 30 days."""
    from datetime import timedelta

    cfg = (await growth.get(session))["loyalty"]
    since = utcnow() - timedelta(days=30)
    balances = select(LoyaltyEntry.user_id, func.sum(LoyaltyEntry.points).label("bal")).group_by(LoyaltyEntry.user_id).subquery()
    members, held = (await session.execute(select(func.count(), func.coalesce(func.sum(balances.c.bal), 0)).where(balances.c.bal > 0))).one()

    async def total(*where) -> int:
        return int((await session.execute(select(func.coalesce(func.sum(LoyaltyEntry.points), 0)).where(LoyaltyEntry.created_at >= since, *where))).scalar_one())

    return {"enabled": bool(cfg["enabled"]), "members_with_points": int(members), "points_held": int(held), "value_held_paise": int(held) * cfg["point_value_paise"],
            "earned_30d": await total(LoyaltyEntry.kind == "earn"), "redeemed_30d": -await total(LoyaltyEntry.kind == "redeem"),
            "expired_30d": -await total(LoyaltyEntry.kind == "reverse", LoyaltyEntry.note.like("Points expired%"))}
