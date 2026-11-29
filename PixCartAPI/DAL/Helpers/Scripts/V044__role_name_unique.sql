-- Two staff roles can never share a name (the column is case-insensitive): a double click on "Create role" made two.
-- Older duplicates get their code appended so the index can be built and nothing is deleted.
UPDATE admin_roles r JOIN admin_roles o ON o.name = r.name AND o.created_at < r.created_at SET r.name = CONCAT(LEFT(r.name, 70), ' (', r.code, ')');
ALTER TABLE admin_roles ADD UNIQUE INDEX uq_admin_roles_name (name);
