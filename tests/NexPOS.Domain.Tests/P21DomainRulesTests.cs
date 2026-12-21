using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Domain.Tests;

public sealed class P21DomainRulesTests
{
    [Fact]
    public void PasswordHash_VerifiesPbkdf2_AndNeverStoresPlaintext()
    {
        var hash = PasswordHash.Hash("Admin@12345");

        Assert.StartsWith("$wx-pbkdf2$v1$", hash);
        Assert.DoesNotContain("Admin@12345", hash, StringComparison.Ordinal);
        Assert.True(PasswordHash.Verify(hash, "Admin@12345"));
        Assert.False(PasswordHash.Verify(hash, "Wrong@12345"));
        Assert.False(PasswordHash.IsLegacy(hash));
    }

    [Fact]
    public void PasswordHash_RecognizesLegacyBcrypt_AndAllowsSimplePasswords()
    {
        Assert.True(PasswordHash.IsLegacy("$2a$10$abcdefghijklmnopqrstuv"));
        Assert.True(PasswordHash.IsLegacy("$2b$10$abcdefghijklmnopqrstuv"));
        Assert.True(PasswordHash.IsLegacy("$2y$10$abcdefghijklmnopqrstuv"));
        Assert.False(PasswordHash.Verify("$2a$10$abcdefghijklmnopqrstuv", "anything"));

        var simpleHash = PasswordHash.Hash("1");
        Assert.True(PasswordHash.Verify(simpleHash, "1"));
        Assert.False(PasswordHash.Verify(simpleHash, "2"));

        Assert.Equal(
            BizErrorCode.PasswordPolicyViolation,
            Assert.Throws<BusinessException>(() => PasswordHash.ValidatePasswordPolicy(string.Empty)).ErrorCode);
        Assert.Equal(
            BizErrorCode.PasswordPolicyViolation,
            Assert.Throws<BusinessException>(() => PasswordHash.ValidatePasswordPolicy(new string('a', 129))).ErrorCode);
    }

    [Fact]
    public void AppUser_BuiltinAdmin_ProtectsUsernameAndEnabledState()
    {
        var user = AppUser.CreateBuiltinAdmin(PasswordHash.Hash("Admin@12345"), DateTime.UtcNow);

        Assert.Equal("admin", user.Username);
        Assert.True(user.IsBuiltin);
        Assert.True(user.MustChangePassword);

        Assert.Equal(
            BizErrorCode.AdminProtected,
            Assert.Throws<BusinessException>(() => user.SetUsername("root")).ErrorCode);
        Assert.Equal(
            BizErrorCode.AdminProtected,
            Assert.Throws<BusinessException>(() => user.SetEnabled(false, DateTime.UtcNow)).ErrorCode);
    }

    [Fact]
    public void Role_BuiltinAdmin_IsProtected_AndCustomRoleRejectsAdminCode()
    {
        var admin = Role.CreateBuiltinAdmin();

        Assert.True(admin.IsBuiltin);
        Assert.True(admin.IsAdmin);
        Assert.Equal(BizErrorCode.AdminProtected, Assert.Throws<BusinessException>(() => admin.SetEnabled(false)).ErrorCode);
        Assert.Equal(BizErrorCode.AdminProtected, Assert.Throws<BusinessException>(() => admin.Update("改名", null)).ErrorCode);
        Assert.Equal(
            BizErrorCode.AdminProtected,
            Assert.Throws<BusinessException>(() => Role.Create("admin", "伪管理员", null)).ErrorCode);
    }

    [Fact]
    public void RolePermission_RejectsUnknownPermissionCode()
    {
        Assert.Equal(
            BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => new RolePermission(1, "system.unknown")).ErrorCode);
        Assert.Equal(PermissionCatalog.UserView, new RolePermission(1, PermissionCatalog.UserView).PermissionCode);
    }

    [Fact]
    public void StoreProfile_UpdateStoreInfo_StoresOptionalFieldsAndValidatesLength()
    {
        var profile = StoreProfile.CreateDefault(DateTime.UtcNow);
        profile.UpdateStoreInfo(
            "  万象旗舰店 ",
            "assets/logo.png",
            "assets/icon.ico",
            "24 小时营业",
            "0755-12345678",
            "深圳市南山区",
            DateTime.UtcNow);

        Assert.Equal("万象旗舰店", profile.StoreName);
        Assert.Equal("assets/logo.png", profile.LogoPath);
        Assert.Equal("0755-12345678", profile.ContactPhone);
        Assert.Equal("深圳市南山区", profile.Address);

        Assert.Throws<BusinessException>(() => profile.UpdateStoreInfo(
            "门店",
            new string('x', 257),
            null,
            null,
            null,
            null,
            DateTime.UtcNow));
    }

    [Fact]
    public void BusinessStrategy_ValidatesBackupTimeAndRefreshMinutes()
    {
        var strategy = BusinessStrategy.CreateDefault(DateTime.UtcNow);
        strategy.Update(true, "08:30", 15, false, DateTime.UtcNow);
        Assert.Equal("08:30", strategy.DailyBackupTime);

        Assert.Throws<BusinessException>(() => strategy.Update(true, "25:00", 5, false, DateTime.UtcNow));
        Assert.Throws<BusinessException>(() => strategy.Update(true, "08:30", 721, false, DateTime.UtcNow));
    }
}
