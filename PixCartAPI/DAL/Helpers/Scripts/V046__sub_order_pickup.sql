-- A seller package can be collected by the customer (store pickup).
ALTER TABLE sub_orders ADD COLUMN is_pickup TINYINT(1) NOT NULL DEFAULT 0;
