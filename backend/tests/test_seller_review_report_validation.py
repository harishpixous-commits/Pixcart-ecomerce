"""A seller reporting a review with an over-long reason gets a clean 422 with field details, not a 500.

The seller route used to take a raw dict and validate it by hand inside the endpoint, so a pydantic
ValidationError escaped as an internal server error while the customer twin of the same endpoint
(typed body) answered 422. This locks the seller route to the same behaviour."""
from __future__ import annotations

from tests.conftest import add_address, login_phone
from tests.test_phase2_money import key, setup, ship_and_deliver


async def test_seller_review_report_long_reason_is_422_not_500(client, admin, categories):
    tn, ka, shirt, phone = await setup(client, admin, categories)
    buyer = await login_phone(client, "9770000152", name="Reason Reporter")
    addr = await add_address(buyer, state="33")
    await buyer.post("/api/cart/items", {"variant_id": shirt["variants"][0]["id"], "qty": 1})
    o = (await buyer.post("/api/orders", {"address_id": addr, "payment_method": "cod", "idempotency_key": key()})).json()["order"]
    await ship_and_deliver(tn, o["sub_orders"][0]["id"])
    r = await buyer.put(f"/api/catalog/products/{shirt['slug']}/reviews", {"rating": 4, "title": "Nice", "body": "Good fabric and fit"})
    assert r.status_code in (200, 201), r.text
    listing = (await tn.get("/api/seller/reviews")).json()
    rid = listing["items"][0]["id"]
    r = await tn.post(f"/api/seller/reviews/{rid}/report", {"reason": "This reason is far longer than twenty characters", "note": "please check"})
    assert r.status_code == 422, f"expected 422, got {r.status_code}: {r.text[:200]}"
    assert r.json()["error"]["code"] == "validation_error", r.text
    r = await tn.post(f"/api/seller/reviews/{rid}/report", {"reason": "offensive", "note": "please check"})
    assert r.status_code == 200, r.text
