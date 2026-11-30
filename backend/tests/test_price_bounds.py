"""Price filter bounds: values outside int64 are a 422, never a database overflow (the .NET API's long binding behaves the same)."""
from __future__ import annotations

INT64_MAX = 9_223_372_036_854_775_807


async def test_price_filters_reject_values_beyond_int64(client):
    for path in ("/api/catalog/products", "/api/catalog/deals"):
        for param in ("min_price", "max_price"):
            r = await client.get(path, params={param: INT64_MAX + 1})
            assert r.status_code == 422, (path, param, r.status_code)
            r = await client.get(path, params={param: 10**30})
            assert r.status_code == 422, (path, param, r.status_code)
            r = await client.get(path, params={param: -1})
            assert r.status_code == 422, (path, param, r.status_code)


async def test_price_filters_accept_int64_max(client):
    for path in ("/api/catalog/products", "/api/catalog/deals"):
        r = await client.get(path, params={"max_price": INT64_MAX})
        assert r.status_code == 200, (path, r.status_code)
