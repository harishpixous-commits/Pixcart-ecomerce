"""A seller package can be collected by the customer (store pickup)."""
from alembic import op

revision = "0070"
down_revision = "0069"
branch_labels = None
depends_on = None


def upgrade() -> None:
    op.execute("ALTER TABLE sub_orders ADD COLUMN IF NOT EXISTS is_pickup boolean NOT NULL DEFAULT false")


def downgrade() -> None:
    op.execute("ALTER TABLE sub_orders DROP COLUMN IF EXISTS is_pickup")
