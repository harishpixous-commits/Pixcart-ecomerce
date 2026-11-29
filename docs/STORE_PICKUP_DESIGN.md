# Store pickup: design for steps 2b to 4

Status: step 1 (switch + warehouse option) and step 2a (read-only pickup options) are done. Everything is off until Admin turns on `store_pickup` and a seller turns on pickup for a warehouse.

## Rules
- Pickup is per seller package, never split: the chosen warehouse must hold every line of that seller's package.
- The customer still picks a saved address (contact and invoice details). That address does not decide the tax or the fee for a pickup package.
- Pickup package: shipping fee 0, `is_interstate = false` (goods are handed over at the warehouse, so place of supply is the warehouse state), stock comes from the chosen warehouse only, no courier, no delivery partner, no tracking.
- Quote and place must agree (the `expected_total` check), so both take the same `pickup` field.
- Free only for now. A handling fee can be added later as a setting.

## Step 2b: place the order (both stacks)
1. `QuoteIn` and `PlaceIn` get `pickup`: a map of seller id to warehouse id (optional, empty by default).
2. Validate each entry with the same rules as `pickup-options` (switch on, warehouse active, pickup enabled, whole package in stock). Anything else is a 400 with a clear message.
3. SubOrder gets `is_pickup` (default false) and `handover_code` (6 digits, made when the package is ready).
4. Place: for a pickup seller, allocate only from the chosen warehouse (lock the inventory rows in the usual order), shipping 0, `is_interstate` false, `is_pickup` true, expected date from dispatch days only.
5. Quote: same totals as place for those sellers.
Tests that must fail without the change: shipping fee is 0 for the pickup seller and unchanged for the other; stock leaves the chosen warehouse; a warehouse without stock or without the flag is refused; switch off refuses; the order total equals the quote.

## Step 3: fulfilment
- Seller: confirm, pack, then "ready for pickup" (makes the handover code, tells the customer, shows hours and address), then "handed over" with the customer's code, which sets the package delivered.
- "Ship" and courier actions are refused for a pickup package.
- Customer: the order page shows the pickup address, hours and code. A package not collected after N days (setting, default 7) can be cancelled by the seller and refunded through the normal cancel path.
- Returns and cancels keep working through the existing rules.

## Step 4: screens (type-check only without npm)
- Checkout: "Pick up" or "Deliver" per seller package when the options endpoint says it can be collected.
- Seller: pickup toggle and hours on the warehouse form; ready and handover buttons.
- Admin: the switch.
