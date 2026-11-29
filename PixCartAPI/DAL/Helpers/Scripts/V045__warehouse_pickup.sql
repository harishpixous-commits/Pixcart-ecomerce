-- Warehouses can offer customer pickup (off by default; the marketplace switch is store_pickup in the growth settings).
ALTER TABLE warehouses ADD COLUMN pickup_enabled TINYINT(1) NOT NULL DEFAULT 0, ADD COLUMN pickup_hours VARCHAR(120) NOT NULL DEFAULT '';
