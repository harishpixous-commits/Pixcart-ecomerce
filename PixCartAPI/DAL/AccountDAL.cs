using Model.DomainModel;
using Utils.Interface;

namespace DAL;

/// <summary>Users, staff roles and seller accounts (the parts every request needs). The auth module adds the rest.</summary>
public partial class AccountDAL(IMySqlDapperHelper db)
{
    public Task<UserModel?> GetUserAsync(Guid id) =>
        db.QueryFirstOrDefaultAsync<UserModel>("SELECT * FROM users WHERE id = @id", new { id });

    public Task<int> UpdateUserNameAsync(Guid userId, string name) =>
        db.ExecuteAsync("UPDATE users SET name = @name, updated_at = UTC_TIMESTAMP(6) WHERE id = @userId", new { userId, name });

    public Task<SellerModel?> GetSellerByUserAsync(Guid userId) =>
        db.QueryFirstOrDefaultAsync<SellerModel>("SELECT * FROM sellers WHERE user_id = @userId", new { userId });

    public Task<IEnumerable<AdminRoleModel>> GetRolesAsync() =>
        db.QueryAsync<AdminRoleModel>("SELECT * FROM admin_roles ORDER BY created_at");

    /// <summary>The newest role change and the role count: if neither moved, a cached role list is still right (also on another server process).</summary>
    public async Task<string> RolesStampAsync()
    {
        var s = await db.QueryFirstOrDefaultAsync<(DateTime? Latest, long N)>("SELECT MAX(updated_at) AS Latest, COUNT(*) AS N FROM admin_roles");
        return $"{s.Latest:O}|{s.N}";
    }

    public Task InsertRoleAsync(AdminRoleModel r) =>
        db.ExecuteAsync(
            "INSERT IGNORE INTO admin_roles (code, name, description, permissions, is_locked, created_at, updated_at) " +
            "VALUES (@Code, @Name, @Description, CAST(@Permissions AS JSON), @IsLocked, @CreatedAt, @UpdatedAt)", r);
}
