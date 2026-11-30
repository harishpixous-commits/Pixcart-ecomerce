-- Store pickup: remember which package already got the "collect it soon" note.
ALTER TABLE sub_orders ADD COLUMN pickup_reminded_at DATETIME(6) NULL;
