-- Store pickup: the seller can extend the hold once per package.
ALTER TABLE sub_orders ADD COLUMN pickup_extended_at DATETIME(6) NULL;
