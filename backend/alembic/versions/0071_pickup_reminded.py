"""Store pickup: remember which package already got the "collect it soon" note."""
from alembic import op

revision = "0071"
down_revision = "0070"
branch_labels = None
depends_on = None


def upgrade() -> None:
    op.execute("ALTER TABLE sub_orders ADD COLUMN IF NOT EXISTS pickup_reminded_at timestamptz")


def downgrade() -> None:
    op.execute("ALTER TABLE sub_orders DROP COLUMN IF EXISTS pickup_reminded_at")
