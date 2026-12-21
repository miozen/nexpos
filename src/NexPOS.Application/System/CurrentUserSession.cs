using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 进程内当前登录身份。界面只读取该会话展示菜单，所有业务用例必须再次调用 EnsurePermission 校验。
/// </summary>
public sealed class CurrentUserSession
{
    private readonly object _sync = new();
    private AuthenticatedUser? _current;

    public AuthenticatedUser? Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public bool IsAuthenticated => Current is not null;

    public void SignIn(AuthenticatedUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_sync)
        {
            _current = user;
        }
    }

    public void SignOut()
    {
        lock (_sync)
        {
            _current = null;
        }
    }

    public bool HasPermission(string permissionCode)
    {
        var user = Current;
        if (user is null || string.IsNullOrWhiteSpace(permissionCode))
        {
            return false;
        }

        return user.IsAdmin || user.Permissions.Contains(permissionCode);
    }

    public void EnsurePermission(string permissionCode)
    {
        if (!HasPermission(permissionCode))
        {
            throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有执行该操作的权限。");
        }
    }

    public void EnsureAuthenticated()
    {
        if (Current is null)
        {
            throw new BusinessException(BizErrorCode.AuthenticationFailed, "请先登录。");
        }
    }

    public void UpdateMustChangePassword(bool mustChangePassword)
    {
        lock (_sync)
        {
            if (_current is null)
            {
                return;
            }

            _current = _current with { MustChangePassword = mustChangePassword };
        }
    }
}
