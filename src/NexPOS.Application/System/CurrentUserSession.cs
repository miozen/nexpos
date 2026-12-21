using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 进程内身份会话：支持收银台会话与后台独立管理员会话严格隔离（UI-003 / UI-014）。
/// 默认作用域读取收银员会话；在 <see cref="BeginAdminScope"/> 作用域内读取独立管理员会话，
/// 退出后台立即释放管理员会话且绝不回退或污染收银员会话。
/// </summary>
public sealed class CurrentUserSession
{
    private readonly object _sync = new();
    private readonly AsyncLocal<bool> _useAdminScope = new();
    private AuthenticatedUser? _cashierUser;
    private AuthenticatedUser? _adminUser;

    /// <summary>当前作用域内的有效用户（后台作用域内为管理员，其余为收银员）。</summary>
    public AuthenticatedUser? Current
    {
        get
        {
            var isAdminScope = _useAdminScope.Value;
            lock (_sync)
            {
                return isAdminScope ? _adminUser : _cashierUser;
            }
        }
    }

    /// <summary>收银台当前登录的收银员身份（不受后台登录/退出影响）。</summary>
    public AuthenticatedUser? CashierUser
    {
        get
        {
            lock (_sync)
            {
                return _cashierUser;
            }
        }
    }

    /// <summary>后台管理工作台独立管理员身份（退出后台即置空）。</summary>
    public AuthenticatedUser? AdminUser
    {
        get
        {
            lock (_sync)
            {
                return _adminUser;
            }
        }
    }

    public bool IsAuthenticated => Current is not null;

    public bool IsAdminSessionActive => AdminUser is not null;

    public bool IsInAdminScope => _useAdminScope.Value;

    public void SignIn(AuthenticatedUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_sync)
        {
            _cashierUser = user;
        }
    }

    public void SignOut()
    {
        lock (_sync)
        {
            _cashierUser = null;
            _adminUser = null;
        }
    }

    /// <summary>建立独立后台管理员会话，不改动原收银员会话。</summary>
    public void SignInAdmin(AuthenticatedUser adminUser)
    {
        ArgumentNullException.ThrowIfNull(adminUser);
        lock (_sync)
        {
            _adminUser = adminUser;
        }
    }

    /// <summary>退出后台并立即释放独立管理员会话，保留原收银员会话。</summary>
    public void SignOutAdmin()
    {
        lock (_sync)
        {
            _adminUser = null;
        }
    }

    /// <summary>
    /// 进入后台管理执行作用域：作用域内所有业务服务的权限校验与操作归属均指向独立管理员会话；
    /// 若管理员会话已释放，则立即视为未认证，绝不降级使用收银员身份。
    /// </summary>
    public IDisposable BeginAdminScope()
    {
        var previous = _useAdminScope.Value;
        _useAdminScope.Value = true;
        return new ScopeGuard(_useAdminScope, previous);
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

    public bool HasAdminPermission(string permissionCode)
    {
        var admin = AdminUser;
        if (admin is null || string.IsNullOrWhiteSpace(permissionCode))
        {
            return false;
        }

        return admin.IsAdmin || admin.Permissions.Contains(permissionCode);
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
        var isAdminScope = _useAdminScope.Value;
        lock (_sync)
        {
            if (isAdminScope)
            {
                if (_adminUser is null)
                {
                    return;
                }

                _adminUser = _adminUser with { MustChangePassword = mustChangePassword };
                return;
            }

            if (_cashierUser is null)
            {
                return;
            }

            _cashierUser = _cashierUser with { MustChangePassword = mustChangePassword };
        }
    }

    private sealed class ScopeGuard(AsyncLocal<bool> flag, bool previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            flag.Value = previous;
        }
    }
}
