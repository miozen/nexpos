namespace NexPOS.Domain.System;

/// <summary>员工与角色的关联。</summary>
public sealed class UserRole
{
    public long UserId { get; private set; }
    public long RoleId { get; private set; }

    private UserRole()
    {
    }

    public UserRole(long userId, long roleId)
    {
        UserId = userId;
        RoleId = roleId;
    }
}
