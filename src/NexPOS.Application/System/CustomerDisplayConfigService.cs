using System.Text.Json;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 客显副屏配置用例（1:1 复刻旧版 GET/PUT /common/display-settings）：
/// 支持总控开关、海报轮播间隔(3-60s)、滚动欢迎语、门店海报素材库、待机轮播排期、
/// 收款码资产映射(渠道名/二维码图/设为默认)，并保留 P3 满减门槛/模板/支付方式编码兼容。
/// </summary>
public sealed class CustomerDisplayConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly IBackupService _backupService;
    private readonly ILogger<CustomerDisplayConfigService> _logger;

    public CustomerDisplayConfigService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        IBackupService backupService,
        ILogger<CustomerDisplayConfigService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _backupService = backupService;
        _logger = logger;
    }

    public string AssetsDirectoryPath => _backupService.AssetsDirectoryPath;

    public Task<CustomerDisplayConfigView> GetAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreView);
        return ReadAsync(async session =>
        {
            var config = await session.GetCustomerDisplayConfigAsync(ct)
                         ?? CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
            return MapView(config);
        }, ct);
    }

    /// <summary>读取配置供客显状态初始化（不强制权限，由已鉴权的界面入口调用）。</summary>
    public Task<CustomerDisplayConfigView> GetForDisplayAsync(CancellationToken ct = default)
        => ReadAsync(async session =>
        {
            var config = await session.GetCustomerDisplayConfigAsync(ct)
                         ?? CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
            return MapView(config);
        }, ct);

    public Task UpdateAsync(UpdateCustomerDisplayConfigRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var config = await session.GetCustomerDisplayConfigAsync(token);
                if (config is null)
                {
                    config = CustomerDisplayConfig.CreateDefault(now);
                    await session.AddCustomerDisplayConfigAsync(config, token);
                }

                var libJson = request.Library is not null ? JsonSerializer.Serialize(request.Library, JsonOpts) : null;
                var playJson = request.Playlist is not null ? JsonSerializer.Serialize(request.Playlist, JsonOpts) : null;
                var qrJson = request.PaymentQrCodes is not null ? JsonSerializer.Serialize(request.PaymentQrCodes, JsonOpts) : null;

                config.Update(
                    request.WelcomeText,
                    request.PromoThreshold,
                    request.PromoTemplate,
                    request.PaymentCodes,
                    now,
                    request.Enabled,
                    request.IntervalSeconds,
                    libJson,
                    playJson,
                    qrJson);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("客显配置已更新。Enabled={Enabled}, Interval={Interval}s", config.Enabled, config.IntervalSeconds);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>将本地选择的图片导入隔离的 assets/display/ 目录，返回相对路径（兼容热备打包）。</summary>
    public string ImportDisplayImage(string sourceFilePath, string subFolder = "posters")
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new BusinessException(BizErrorCode.ValidationFailed, "所选图片文件不存在。");

        var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp"))
            throw new BusinessException(BizErrorCode.ValidationFailed, "仅支持 PNG / JPG / WEBP / BMP 格式图片。");

        var info = new FileInfo(sourceFilePath);
        if (info.Length > 10L * 1024 * 1024)
            throw new BusinessException(BizErrorCode.ValidationFailed, "单张图片大小不能超过 10 MB。");

        var targetDir = Path.Combine(_backupService.AssetsDirectoryPath, "display", subFolder);
        Directory.CreateDirectory(targetDir);
        var fileName = $"{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..24] + ext;
        var destPath = Path.Combine(targetDir, fileName);
        File.Copy(sourceFilePath, destPath, overwrite: true);
        return Path.Combine("display", subFolder, fileName).Replace('\\', '/');
    }

    public string ResolveAssetFullPath(string relativeOrFullPath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrFullPath)) return string.Empty;
        if (Path.IsPathRooted(relativeOrFullPath)) return relativeOrFullPath;
        return Path.Combine(_backupService.AssetsDirectoryPath, relativeOrFullPath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static CustomerDisplayConfigView MapView(CustomerDisplayConfig c)
    {
        var library = DeserializeList<string>(c.LibraryJson);
        var playlist = DeserializeList<string>(c.PlaylistJson);
        var qrCodes = DeserializeList<DisplayPaymentQrItem>(c.PaymentQrCodesJson);
        return new CustomerDisplayConfigView(
            c.WelcomeText,
            c.PromoThreshold,
            c.PromoTemplate,
            c.PaymentCodes,
            c.Enabled,
            c.IntervalSeconds,
            library,
            playlist,
            qrCodes);
    }

    private static List<T> DeserializeList<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<T>>(json, JsonOpts) ?? []; }
        catch { return []; }
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
