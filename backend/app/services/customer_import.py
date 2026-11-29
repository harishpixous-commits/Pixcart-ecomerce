"""Staff bring customers in from a spreadsheet (CSV). Nothing is sent to the customers: the accounts just exist, and each
person signs in with a one-time code on their mobile. Checked first (dry run), saved only on a second call."""
from __future__ import annotations

import csv
import io
from typing import Any

from sqlalchemy import select
from sqlalchemy.ext.asyncio import AsyncSession

from app.core.errors import ApiError
from app.core.validators import normalize_mobile
from app.models import User
from app.services.csvsafe import clean

CSV_MAX_BYTES = 1024 * 1024
MAX_ROWS = 500
YES = {"yes", "y", "true", "1", "on"}


def template_csv() -> str:
    return "name,phone,email,marketing,tags,note\nAsha Rao,9876543210,asha@example.com,yes,VIP;wholesale,Met at the Salem fair\n"


def _email_ok(v: str) -> bool:
    local, _, domain = v.partition("@")
    return bool(local) and "." in domain and " " not in v and len(v) <= 254 and domain.count("@") == 0


async def import_csv(session: AsyncSession, data: bytes, dry_run: bool) -> dict[str, Any]:
    if len(data) > CSV_MAX_BYTES:
        raise ApiError("File is too large (1 MB max)", "file_too_large")
    try:
        text = data.decode("utf-8-sig")
    except UnicodeDecodeError:
        raise ApiError("Save the file as CSV (UTF-8)", "invalid_file") from None
    reader = csv.DictReader(io.StringIO(clean(text)))
    fields = {(f or "").strip().lower() for f in (reader.fieldnames or [])}
    if not {"name", "phone"} <= fields:
        raise ApiError("The file needs a name column and a phone column", "invalid_file")
    parsed = [{(k or "").strip().lower(): (v or "").strip() for k, v in r.items() if k} for r in reader]
    if not parsed or len(parsed) > MAX_ROWS:
        raise ApiError(f"The file needs between 1 and {MAX_ROWS} rows", "invalid_rows")
    phones: dict[int, str] = {}
    for n, r in enumerate(parsed, start=2):
        try:
            phones[n] = normalize_mobile(r.get("phone", ""))
        except ValueError:
            continue
    emails = {r.get("email", "").lower() for r in parsed if r.get("email")}
    have_phone = set((await session.execute(select(User.phone).where(User.phone.in_(set(phones.values()))))).scalars()) if phones else set()
    have_email = set((await session.execute(select(User.email).where(User.email.in_(emails)))).scalars()) if emails else set()
    out, new_rows, seen_phone, seen_email = [], [], set(), set()
    for n, r in enumerate(parsed, start=2):
        name = " ".join(r.get("name", "").split())
        email = r.get("email", "").lower()
        phone = phones.get(n)
        status, msg = "new", ""
        if len(name) < 2 or len(name) > 120:
            status, msg = "invalid", "Name needs 2 to 120 characters"
        elif phone is None:
            status, msg = "invalid", "Enter a 10-digit Indian mobile number"
        elif email and not _email_ok(email):
            status, msg = "invalid", "That email does not look right"
        elif phone in have_phone:
            status, msg = "exists", "A customer with this mobile already exists"
        elif phone in seen_phone:
            status, msg = "duplicate", "This mobile is already earlier in the file"
        elif email and email in have_email:
            status, msg = "email_taken", "Another account already uses this email"
        elif email and email in seen_email:
            status, msg = "duplicate", "This email is already earlier in the file"
        if status == "new":
            seen_phone.add(phone)
            if email:
                seen_email.add(email)
            tags = list(dict.fromkeys(" ".join(t.split())[:30] for t in r.get("tags", "").split(";") if t.strip()))[:10]
            new_rows.append(User(phone=phone, name=name, email=email or None, marketing_opt_in=r.get("marketing", "").lower() in YES,
                                 staff_tags=tags or None, staff_note=r.get("note", "")[:1000] or None))
        out.append({"row": n, "name": name[:120], "phone": phone or r.get("phone", "")[:20], "status": status, "message": msg})
    created = 0
    if not dry_run and new_rows:
        session.add_all(new_rows)
        await session.flush()
        created = len(new_rows)
    return {"dry_run": dry_run, "total": len(out), "new": len(new_rows), "created": created, "skipped": len(out) - len(new_rows), "rows": out}
