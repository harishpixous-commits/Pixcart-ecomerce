"""Every admin route that asks for a permission refuses a staff member whose role has only the dashboard, and
every /api/admin route asks for one (or is on the short list of routes any signed-in staff member may use)."""
from __future__ import annotations

import uuid

from fastapi.routing import APIRoute

from app.db import SessionLocal, utcnow
from app.main import app
from app.models import AdminRole
from tests.test_delivery import staff_with_role

# routes any signed-in staff member may use whatever their role (their own account, the shell's menu and counters)
OPEN_TO_ALL_STAFF_PREFIXES = ("/api/admin/me", "/api/admin/account", "/api/admin/prefs", "/api/admin/notifications", "/api/admin/search")


def _permissions(dependant) -> set[str]:
    found: set[str] = set()
    for d in dependant.dependencies:
        call = d.call
        if getattr(call, "__qualname__", "") == "require.<locals>._dep" and call.__closure__:
            found |= {c.cell_contents for c in call.__closure__ if isinstance(c.cell_contents, str)}
        found |= _permissions(d)
    return found


def _all_routes(routes):
    for r in routes:
        inner = getattr(r, "original_router", None)
        if inner is not None:
            yield from _all_routes(inner.routes)
        elif isinstance(r, APIRoute):
            yield r


def _admin_routes():
    for r in _all_routes(app.routes):
        if r.path.startswith("/api/admin/"):
            for m in sorted(r.methods - {"HEAD", "OPTIONS"}):
                yield m, r.path, _permissions(r.dependant)


async def test_dashboard_only_staff_is_refused_everywhere_a_permission_is_asked(client, admin):
    async with SessionLocal() as s:
        s.add(AdminRole(code="viewer", name="Viewer", description="Dashboard only", permissions=["dashboard"], created_at=utcnow(), updated_at=utcnow()))
        await s.commit()
    viewer = await staff_with_role(client, "viewer", "viewer@kadai.in")
    asked = [(m, p, perms) for m, p, perms in _admin_routes() if perms - {"dashboard"}]
    assert len(asked) > 100, len(asked)
    leaks = []
    for m, path, perms in asked:
        url = path
        for seg in [x for x in path.split("/") if x.startswith("{")]:
            url = url.replace(seg, str(uuid.uuid4()) if not seg.endswith("code}") and not seg.endswith("kind}") else "x")
        fn = getattr(viewer, m.lower())
        r = await (fn(url) if m in ("GET", "DELETE") else fn(url, {}))
        if r.status_code != 403:
            leaks.append((m, path, sorted(perms), r.status_code))
    assert not leaks, leaks[:15]


# these check the permission inside, per export or per AI task, so the routes carry no fixed one
CHECKED_INSIDE = ("/api/admin/exports", "/api/admin/ai/tasks/", "/api/admin/ai/runs/{run_id}/")


async def test_every_admin_route_asks_for_a_permission_or_is_a_known_open_one():
    open_routes = [(m, p) for m, p, perms in _admin_routes()
                   if not perms and not p.startswith(OPEN_TO_ALL_STAFF_PREFIXES) and not p.startswith(CHECKED_INSIDE)]
    assert not open_routes, open_routes


async def test_exports_and_ai_tasks_check_the_permission_of_each_one(client, admin):
    from app.ai.tasks import TASKS
    from app.services import exports

    async with SessionLocal() as s:
        s.add(AdminRole(code="viewer", name="Viewer", description="Dashboard only", permissions=["dashboard"], created_at=utcnow(), updated_at=utcnow()))
        await s.commit()
    viewer = await staff_with_role(client, "viewer", "viewer2@kadai.in")
    leaks = []
    for name, spec in exports.ADMIN_EXPORTS.items():
        if spec.permission != "dashboard":
            r = await viewer.get(f"/api/admin/exports/{name}.csv")
            if r.status_code != 403:
                leaks.append(("export", name, r.status_code))
    assert len(exports.ADMIN_EXPORTS) > 10
    for key, spec in TASKS.items():
        if spec.audience == "admin" and spec.permission != "dashboard":
            r = await viewer.post(f"/api/admin/ai/tasks/{key}", {})
            if r.status_code != 403:
                leaks.append(("ai task", key, r.status_code))
    listed = (await viewer.get("/api/admin/exports")).json()["items"]
    assert all(i.get("name") and exports.ADMIN_EXPORTS[i["name"]].permission == "dashboard" for i in listed), listed
    assert not leaks, leaks
