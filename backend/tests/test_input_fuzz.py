"""Input-validation sweep: every POST/PUT/PATCH route gets oversize, unicode, negative and wrong-type values in each body field,
as admin, as a seller and as a shopper. The answer may be any 2xx/3xx/4xx, never a 5xx or an unhandled exception."""
from __future__ import annotations

import copy
import uuid

from app.main import app
from tests.conftest import login_phone
from tests.test_phase2_money import setup

SKIP = ("/logout", "/webhook", "/webhooks", "/upload", "/import", "/images", "/videos", "/documents", "/photo", "/app", "/files", "/media", "/restore", "/backup")
BAD = ["x" * 20000, "\u0000", "😀" * 300, "\u202eabc", "-1", "9" * 40, "' OR 1=1 --", "<script>alert(1)</script>"]
BAD_NUM = [-1, 0, 2**63, 10**30, -(2**63), 1.5e308]
WRONG = [None, [], {}, True, "abc", [1, 2], {"a": 1}]


def _resolve(schema, comps, depth=0):
    if depth > 6 or not isinstance(schema, dict):
        return {}
    if "$ref" in schema:
        return _resolve(comps.get(schema["$ref"].split("/")[-1], {}), comps, depth + 1)
    for k in ("anyOf", "oneOf"):
        if k in schema:
            opts = [o for o in schema[k] if o.get("type") != "null"]
            return _resolve(opts[0], comps, depth + 1) if opts else {}
    if "allOf" in schema:
        return _resolve(schema["allOf"][0], comps, depth + 1)
    return {**schema, "properties": {k: _resolve(v, comps, depth + 1) for k, v in schema.get("properties", {}).items()}, "_items": _resolve(schema["items"], comps, depth + 1) if "items" in schema else None}


def _sample(s):
    t = s.get("type")
    if "enum" in s:
        return s["enum"][0]
    if t == "object" or "properties" in s:
        return {k: _sample(v) for k, v in s.get("properties", {}).items()}
    if t == "array":
        return [_sample(s["_items"])] if s.get("_items") else []
    if t == "integer":
        return max(1, int(s.get("minimum", 1)))
    if t == "number":
        return 1.0
    if t == "boolean":
        return True
    if s.get("format") == "uuid":
        return str(uuid.uuid4())
    return "abc"


def _mutations(base):
    out = []
    if not isinstance(base, dict):
        return out
    for k, v in base.items():
        vals = list(WRONG)
        if isinstance(v, str):
            vals += BAD
        elif isinstance(v, (int, float)) and not isinstance(v, bool):
            vals += BAD_NUM
        for bad in vals:
            m = copy.deepcopy(base)
            m[k] = bad
            out.append((k, m))
    return out


async def test_no_post_put_patch_route_answers_with_a_server_error(client, admin, categories):
    tn, ka, shirt, phone_p = await setup(client, admin, categories)
    buyer = await login_phone(client, "9760000001", "Fuzz Buyer")
    comps = app.openapi().get("components", {}).get("schemas", {})
    bad: list[str] = []
    seen: dict[int, int] = {}
    n = 0
    for path, ops in sorted(app.openapi()["paths"].items()):
        if any(x in path for x in SKIP):
            continue
        for method, op in ops.items():
            if method not in ("post", "put", "patch"):
                continue
            body_s = (op.get("requestBody", {}).get("content", {}).get("application/json", {}).get("schema"))
            if body_s is None:
                continue
            base = _sample(_resolve(body_s, comps))
            url = path
            for p in op.get("parameters", []):
                if p["in"] == "path":
                    url = url.replace("{" + p["name"] + "}", str(uuid.uuid4()))
            who = admin if path.startswith("/api/admin") else tn if path.startswith("/api/seller") else buyer
            cases = [("base", base)] + _mutations(base)
            for field, payload in cases:
                n += 1
                try:
                    r = await who.c.request(method.upper(), url, json=payload, headers=who.h())
                    seen[r.status_code // 100] = seen.get(r.status_code // 100, 0) + 1
                    if r.status_code >= 500:
                        bad.append(f"{method.upper()} {path} {field} -> {r.status_code}")
                except Exception as exc:  # an unhandled exception is a 500
                    bad.append(f"{method.upper()} {path} {field} -> EXC {type(exc).__name__}: {str(exc)[:80]}")
    print("cases", n, "by class", seen)
    assert seen.get(4, 0) > 1000, seen  # the sweep really reached validation, not just a wall of 401s
    uniq = sorted(set(bad))
    print("\n".join(uniq[:80]))
    assert not uniq, f"{len(uniq)} server errors"
