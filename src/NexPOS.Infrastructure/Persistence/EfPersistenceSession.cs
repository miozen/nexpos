using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence;

public sealed class EfPersistenceSessionFactory : IPersistenceSessionFactory
{
    private readonly IDbContextFactory<WanxiangDbContext> _dbContextFactory;

    public EfPersistenceSessionFactory(IDbContextFactory<WanxiangDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    public async Task<IPersistenceSession> CreateSessionAsync(CancellationToken ct = default)
    {
        var dbContext = await _dbContextFactory.CreateDbContextAsync(ct);
        return new EfPersistenceSession(dbContext);
    }
}

internal sealed partial class EfPersistenceSession : IPersistenceSession
{
    private readonly WanxiangDbContext _dbContext;
    private IDbContextTransaction? _transaction;

    public EfPersistenceSession(WanxiangDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task BeginTransactionAsync(CancellationToken ct = default)
    {
        if (_transaction is not null)
        {
            return;
        }

        _transaction = await _dbContext.Database.BeginTransactionAsync(ct);
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        if (_transaction is not null)
        {
            await _transaction.CommitAsync(ct);
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public async Task RollbackAsync(CancellationToken ct = default)
    {
        if (_transaction is null)
        {
            return;
        }

        var tx = _transaction;
        _transaction = null;
        try
        {
            // STAB-25: 回滚必须使用 CancellationToken.None，防止已取消令牌中断回滚并掩盖原始异常
            await tx.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // 连接已断开或事务已自动回滚时不再向上抛出，避免覆盖业务 catch 块中的原始异常
        }
        finally
        {
            try { await tx.DisposeAsync(); } catch { }
        }
    }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
        => _dbContext.SaveChangesAsync(ct);
}