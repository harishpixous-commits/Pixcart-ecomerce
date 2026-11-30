"""Store pickup: the seller can extend the hold once per package."""
from alembic import op

revision = "0072"
down_revision = "0071"
branch_labels = None
depends_on = None


def upgrade() -> None:
    op.execute("ALTER TABLE sub_orders ADD COLUMN IF NOT EXISTS pickup_extended_at timestamptz")


def downgrade() -> None:
    op.execute("ALTER TABLE sub_orders DROP COLUMN IF EXISTS pickup_extended_at")
