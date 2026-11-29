"""Warehouses can offer customer pickup (off by default)."""
from alembic import op

revision = "0069"
down_revision = "0068"
branch_labels = None
depends_on = None


def upgrade() -> None:
    op.execute("ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS pickup_enabled boolean NOT NULL DEFAULT false")
    op.execute("ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS pickup_hours varchar(120) NOT NULL DEFAULT ''")


def downgrade() -> None:
    op.execute("ALTER TABLE warehouses DROP COLUMN IF EXISTS pickup_hours")
    op.execute("ALTER TABLE warehouses DROP COLUMN IF EXISTS pickup_enabled")
