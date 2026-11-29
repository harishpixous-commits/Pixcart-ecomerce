"""Staff import customers from a CSV: checked first, saved on a second call, nobody is messaged."""
from __future__ import annotations

from sqlalchemy import func, select

from app.db import SessionLocal
from app.models import User
from tests.conftest import login_phone

CSV = (
    "name,phone,email,marketing,tags,note\n"
    "Asha Rao,9876500001,asha@example.com,yes,VIP;wholesale,Met at the fair\n"
    "Bala K,98765 00002,,no,,\n"
    "X,9876500003,,,,\n"
    "Chitra,12345,,,,\n"
    "Dev Anand,9876500004,not-an-email,,,\n"
    "Asha Again,9876500001,,,,\n"
    "Existing Person,9876500099,,,,\n"
    "=Evil Name,9876500005,,,,\n"
)


async def _upload(client, admin, data: bytes, dry_run: bool):
    return await client.post(f"/api/admin/customers/import?dry_run={'true' if dry_run else 'false'}", headers=admin.h(), files={"file": ("c.csv", data, "text/csv")})


async def test_customer_import_checks_first_then_saves(client, admin):
    await login_phone(client, "9876500099", name="Existing Person")
    r = await _upload(client, admin, CSV.encode(), True)
    assert r.status_code == 200, r.text
    body = r.json()
    status = {x["row"]: x["status"] for x in body["rows"]}
    assert status == {2: "new", 3: "new", 4: "invalid", 5: "invalid", 6: "invalid", 7: "duplicate", 8: "exists", 9: "new"}
    assert body["new"] == 3 and body["created"] == 0 and body["skipped"] == 5
    async with SessionLocal() as s:
        assert (await s.execute(select(func.count()).select_from(User).where(User.phone == "9876500001"))).scalar_one() == 0

    r = await _upload(client, admin, CSV.encode(), False)
    assert r.status_code == 200 and r.json()["created"] == 3, r.text
    async with SessionLocal() as s:
        asha = (await s.execute(select(User).where(User.phone == "9876500001"))).scalar_one()
        assert asha.email == "asha@example.com" and asha.marketing_opt_in is True and asha.staff_tags == ["VIP", "wholesale"] and asha.staff_note == "Met at the fair"
        bala = (await s.execute(select(User).where(User.phone == "9876500002"))).scalar_one()
        assert bala.marketing_opt_in is False
    # the same file again adds nobody
    again = (await _upload(client, admin, CSV.encode(), False)).json()
    assert again["created"] == 0 and again["new"] == 0


async def test_customer_import_refuses_bad_files_and_non_staff(client, admin):
    assert (await _upload(client, admin, b"name,city\nA,B\n", True)).status_code == 400
    assert (await _upload(client, admin, b"", True)).status_code in (400, 422)
    assert (await _upload(client, admin, b"\xff\xfe\x00bad", True)).status_code in (400, 422)
    big = b"name,phone\n" + b"".join(f"Person {i},98765{i:05d}\n".encode() for i in range(501))
    assert (await _upload(client, admin, big, True)).status_code in (400, 422)
    buyer = await login_phone(client, "9876500777", name="Shopper")
    r = await client.post("/api/admin/customers/import", headers=buyer.h(), files={"file": ("c.csv", CSV.encode(), "text/csv")})
    assert r.status_code == 403
    t = await client.get("/api/admin/customers/import-template.csv", headers=admin.h())
    assert t.status_code == 200 and t.text.startswith("name,phone")
