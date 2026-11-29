"""Two staff roles can never share a name (ignoring case): a double click on "Create role" made two"""
from alembic import op

revision = "0068"
down_revision = "0067"
branch_labels = None
depends_on = None


def upgrade() -> None:
    # Any older duplicate gets its code appended so the index can be built and nothing is deleted.
    op.execute(
        "UPDATE admin_roles r SET name = left(r.name, 70) || ' (' || r.code || ')' "
        "WHERE EXISTS (SELECT 1 FROM admin_roles o WHERE lower(o.name) = lower(r.name) AND o.created_at < r.created_at)"
    )
    op.execute("CREATE UNIQUE INDEX IF NOT EXISTS uq_admin_roles_name_lower ON admin_roles (lower(name))")


def downgrade() -> None:
    op.execute("DROP INDEX IF EXISTS uq_admin_roles_name_lower")
