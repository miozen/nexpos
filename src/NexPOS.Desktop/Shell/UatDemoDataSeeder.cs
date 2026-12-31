using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Shell;

/// <summary>
/// 隔离 UAT 演示数据预置器（仅在显式传入 --seed-uat 且指定 --data-dir 时执行，绝不触碰生产目录）。
/// 幂等写入：将 admin 密码设为 123（免首登改密），并预置品牌、等级、分类、商品、价格矩阵、组合套餐、入库/盘点/报损流水与会员档案。
/// </summary>
public static class UatDemoDataSeeder
{
    public const string UatPassword = "123";

    public static async Task SeedAsync(IServiceProvider services, ILogger logger)
    {
        var authService = services.GetRequiredService<AuthenticationService>();
        var session = services.GetRequiredService<CurrentUserSession>();
        var goodsService = services.GetRequiredService<GoodsManagementService>();
        var inventoryService = services.GetRequiredService<InventoryManagementService>();
        var memberService = services.GetRequiredService<MemberManagementService>();
        var assetService = services.GetRequiredService<MemberAssetBenefitService>();
        var roleService = services.GetRequiredService<RoleManagementService>();
        var userService = services.GetRequiredService<UserManagementService>();

        // 1. 将 admin 密码幂等设置为 123（免强制改密）
        AuthenticatedUser adminUser;
        try
        {
            adminUser = await authService.LoginAsync("admin", UatPassword);
            if (adminUser.MustChangePassword)
            {
                await authService.ChangeOwnPasswordAsync(adminUser.Id, UatPassword, UatPassword);
                adminUser = await authService.LoginAsync("admin", UatPassword);
            }
        }
        catch
        {
            const string initialPwd = "Admin@12345";
            adminUser = await authService.LoginAsync("admin", initialPwd);
            await authService.ChangeOwnPasswordAsync(adminUser.Id, initialPwd, UatPassword);
            adminUser = await authService.LoginAsync("admin", UatPassword);
        }

        session.SignInAdmin(adminUser);
        try
        {
            using (session.BeginAdminScope())
            {
                await SeedCashierAccountAsync(roleService, userService, logger);
                await SeedGoodsAndInventoryAsync(goodsService, inventoryService, logger);
                await SeedMembersAsync(memberService, goodsService, logger);
                await SeedMemberAssetsAndBenefitsAsync(assetService, memberService, goodsService, logger);
                await SeedDemoSalesOrdersAsync(services, goodsService, memberService, logger);
            }
        }
        finally
        {
            session.SignOutAdmin();
            session.SignOut();
        }
    }

    private static async Task SeedCashierAccountAsync(
        RoleManagementService roleService,
        UserManagementService userService,
        ILogger logger)
    {
        var roles = await roleService.ListRolesAsync();
        var cashierRole = roles.FirstOrDefault(r => string.Equals(r.RoleCode, "CASHIER", StringComparison.OrdinalIgnoreCase));
        long cashierRoleId;
        if (cashierRole is null)
        {
            cashierRoleId = await roleService.CreateRoleAsync("CASHIER", "收银员", "前台收银操作角色");
            await roleService.SetRolePermissionsAsync(cashierRoleId, [PermissionCatalog.PosCashier]);
        }
        else
        {
            cashierRoleId = cashierRole.Id;
        }

        var users = await userService.ListUsersAsync();
        if (!users.Any(u => string.Equals(u.Username, "cashier01", StringComparison.OrdinalIgnoreCase)))
        {
            await userService.CreateUserAsync(new CreateUserRequest("cashier01", "收银员小王", UatPassword, [cashierRoleId]));
            logger.LogInformation("UAT 预置收银员账号 cashier01（密码 123）。");
        }
    }

    private static async Task SeedGoodsAndInventoryAsync(
        GoodsManagementService goodsService,
        InventoryManagementService inventoryService,
        ILogger logger)
    {
        // 会员等级字典
        var levels = await goodsService.ListMemberLevelsAsync();
        if (levels.Count == 0)
        {
            await goodsService.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("LY-HG", "绿叶惠购", 1, true));
            await goodsService.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("LY-VIP", "绿叶VIP", 2, true));
            await goodsService.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("WY-TS", "宛伊天使", 3, true));
            await goodsService.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("WY-ZS", "宛伊钻石", 4, true));
        }

        var catalog = await goodsService.GetCatalogAsync();
        long lyBrandId, wyBrandId, xcBrandId;
        if (catalog.Brands.Count == 0)
        {
            lyBrandId = await goodsService.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, "日化洗护主力品牌"));
            await goodsService.SetBrandPricingAsync(lyBrandId, new SetBrandPricingRequest(true, "LY-HG,LY-VIP"));

            wyBrandId = await goodsService.AddBrandAsync(new CreateProductBrandRequest("宛伊", null, "护肤美妆专供品牌"));
            await goodsService.SetBrandPricingAsync(wyBrandId, new SetBrandPricingRequest(false, "WY-TS,WY-ZS"));

            xcBrandId = await goodsService.AddBrandAsync(new CreateProductBrandRequest("孝慈", null, "养生护理系列"));
            await goodsService.AddBrandAsync(new CreateProductBrandRequest("艾美", null, string.Empty));
        }
        else
        {
            lyBrandId = catalog.Brands.FirstOrDefault(b => b.Name == "绿叶")?.Id ?? catalog.Brands[0].Id;
            wyBrandId = catalog.Brands.FirstOrDefault(b => b.Name == "宛伊")?.Id ?? catalog.Brands[0].Id;
            xcBrandId = catalog.Brands.FirstOrDefault(b => b.Name == "孝慈")?.Id ?? catalog.Brands[0].Id;
        }

        long catBeautyId, catHomeId, catDailyId;
        if (catalog.Categories.Count == 0)
        {
            catBeautyId = await goodsService.AddCategoryAsync(new CreateProductCategoryRequest(0, "个护美妆", null));
            catHomeId = await goodsService.AddCategoryAsync(new CreateProductCategoryRequest(0, "厨卫清洁", null));
            catDailyId = await goodsService.AddCategoryAsync(new CreateProductCategoryRequest(0, "日用百货", null));
        }
        else
        {
            catBeautyId = catalog.Categories[0].Id;
            catHomeId = catalog.Categories.Count > 1 ? catalog.Categories[1].Id : catBeautyId;
            catDailyId = catalog.Categories.Count > 2 ? catalog.Categories[2].Id : catBeautyId;
        }

        catalog = await goodsService.GetCatalogAsync();
        if (catalog.Products.Count == 0)
        {
            var p1 = await goodsService.AddProductAsync(new CreateProductRequest(
                lyBrandId, catBeautyId, "6901001", "绿叶氨基酸温和洁面乳", 18m, 38m, "支", "120g", "温和控油不紧绷", true, false,
                [new LevelPriceInput("LY-HG", 26m, 12m), new LevelPriceInput("LY-VIP", 22m, 16m)]));

            var p2 = await goodsService.AddProductAsync(new CreateProductRequest(
                lyBrandId, catBeautyId, "6901002", "绿叶丝柔亮泽洗发露", 24m, 49m, "瓶", "500ml", "柔顺滋养修护", true, false,
                [new LevelPriceInput("LY-HG", 35m, 14m), new LevelPriceInput("LY-VIP", 30m, 19m)]));

            var p3 = await goodsService.AddProductAsync(new CreateProductRequest(
                lyBrandId, catHomeId, "6901003", "绿叶酵素浓缩洗衣液", 15m, 32m, "桶", "2kg", "低泡易漂洗", true, false,
                [new LevelPriceInput("LY-HG", 24m, 8m), new LevelPriceInput("LY-VIP", 20m, 12m)]));

            var p4 = await goodsService.AddProductAsync(new CreateProductRequest(
                wyBrandId, catBeautyId, "6902001", "宛伊润肤修护蛇油膏", 45m, 168m, "盒", "50g", "秋冬防干裂滋润", true, false,
                [new LevelPriceInput("WY-TS", 110m, 0m), new LevelPriceInput("WY-ZS", 90m, 0m)]));

            var p5 = await goodsService.AddProductAsync(new CreateProductRequest(
                wyBrandId, catBeautyId, "6902002", "宛伊玻尿酸水光面膜", 38m, 128m, "盒", "5片装", "深层补水保湿", true, false,
                [new LevelPriceInput("WY-TS", 88m, 0m), new LevelPriceInput("WY-ZS", 75m, 0m)]));

            var p6 = await goodsService.AddProductAsync(new CreateProductRequest(
                xcBrandId, catDailyId, "6903001", "孝慈草本养生足浴包", 22m, 58m, "袋", "30包", "艾草生姜配方", true, false, null));

            var comboId = await goodsService.AddProductAsync(new CreateProductRequest(
                lyBrandId, catBeautyId, "6909001", "绿叶洗护超值组合礼盒", 40m, 79m, "套", "洁面+洗发", "门店畅销洗护礼盒", true, true,
                [new LevelPriceInput("LY-HG", 59m, 20m), new LevelPriceInput("LY-VIP", 52m, 27m)]));
            await goodsService.AddComboItemAsync(comboId, p1, 1);
            await goodsService.AddComboItemAsync(comboId, p2, 1);

            // 预置采购入库 / 盘点 / 报损流水，保证 R3.4 全页有丰富实测数据
            await inventoryService.InboundAsync(new CreateInboundRequest(
            [
                new InventoryLineInput(p1, 40, 18m),
                new InventoryLineInput(p2, 35, 24m),
                new InventoryLineInput(p3, 50, 15m),
                new InventoryLineInput(p4, 25, 45m),
                new InventoryLineInput(p5, 20, 38m),
                new InventoryLineInput(p6, 30, 22m)
            ], "UAT 初始采购入库"));

            await inventoryService.CheckAsync(new CreateCheckRequest(
            [
                new InventoryLineInput(p1, 42, 0m),
                new InventoryLineInput(p4, 24, 0m)
            ], "UAT 例行抽盘校验"));

            await inventoryService.OutboundAsync(new CreateOutboundRequest(
            [
                new InventoryLineInput(p3, 2, 15m)
            ], "运输挤压包装破损"));

            logger.LogInformation("UAT 预置品牌、分类、7 件商品（含套餐）及入库/盘点/报损流水完成。");
        }
    }

    private static async Task SeedMembersAsync(
        MemberManagementService memberService,
        GoodsManagementService goodsService,
        ILogger logger)
    {
        var existing = await memberService.ListMembersAsync(new MemberQuery(null, null, null, null, Page: 1, Size: 10));
        if (existing.Total > 0)
        {
            return;
        }

        var catalog = await goodsService.GetCatalogAsync();
        var lyId = catalog.Brands.FirstOrDefault(b => b.Name == "绿叶")?.Id.ToString();
        var wyId = catalog.Brands.FirstOrDefault(b => b.Name == "宛伊")?.Id.ToString();

        var vipLevels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (lyId is not null) vipLevels[lyId] = "LY-VIP";
        if (wyId is not null) vipLevels[wyId] = "WY-ZS";

        var hgLevels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (lyId is not null) hgLevels[lyId] = "LY-HG";

        var tsLevels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (wyId is not null) tsLevels[wyId] = "WY-TS";

        await memberService.UpsertAsync(new MemberUpsertRequest(null, "林清韵", "MEMBER", "13800138001", "", "", "", "", 0m, "常客，偏好护肤与洗护礼盒", vipLevels));
        await memberService.UpsertAsync(new MemberUpsertRequest(null, "周明轩", "MEMBER", "13900139002", "", "", "", "", 0m, "绿叶老客户", hgLevels));
        await memberService.UpsertAsync(new MemberUpsertRequest(null, "陈思瑶", "MEMBER", "13700137003", "", "", "", "", 0m, "周末消费活跃", tsLevels));
        await memberService.UpsertAsync(new MemberUpsertRequest(null, "赵安宁", "MEMBER", "13600136004", "", "", "", "", 0m, "普通零售会员", null));
        await memberService.UpsertAsync(new MemberUpsertRequest(null, "孙嘉禾", "MEMBER", "13500135005", "", "", "", "", 0m, "新客建档", hgLevels));

        logger.LogInformation("UAT 预置 5 位演示会员档案完成。");
    }

    private static async Task SeedMemberAssetsAndBenefitsAsync(
        MemberAssetBenefitService assetService,
        MemberManagementService memberService,
        GoodsManagementService goodsService,
        ILogger logger)
    {
        var rules = await assetService.ListCouponRulesAsync();
        long rule100Id;
        if (rules.Count == 0)
        {
            var r1 = await assetService.CreateCouponRuleAsync("满100减10通用满减券", 100m, 10m, 0, "仅参与满减商品可用");
            await assetService.CreateCouponRuleAsync("满200减25专享满减券", 200m, 25m, 0, "仅参与满减商品可用");
            rule100Id = r1.Id;
        }
        else
        {
            rule100Id = rules[0].Id;
        }

        var catalog = await goodsService.GetCatalogAsync();
        var lyBrand = catalog.Brands.FirstOrDefault(b => b.Name == "绿叶") ?? catalog.Brands.FirstOrDefault();
        var wyBrand = catalog.Brands.FirstOrDefault(b => b.Name == "宛伊") ?? lyBrand;
        if (lyBrand is null || wyBrand is null) return;

        var tiers = await assetService.ListBenefitTiersAsync();
        if (tiers.Count == 0)
        {
            await assetService.SaveBenefitTierAsync(new SaveBenefitTierRequest(
                null, lyBrand.Id, NexPOS.Domain.Members.BrandBenefitTier.TypeQuantity,
                "绿叶洗护10件囤货卡", 10m, 0m, 260m, null, true, 10, "随时分批到店提货"));
            await assetService.SaveBenefitTierAsync(new SaveBenefitTierRequest(
                null, wyBrand.Id, NexPOS.Domain.Members.BrandBenefitTier.TypeTarget,
                "宛伊累计满1000晋升钻石", 0m, 1000m, 0m, "WY-ZS", true, 20, "累计达标自动升级"));
        }

        var packages = await assetService.ListAmountPackagesAsync();
        if (packages.Count == 0)
        {
            await assetService.SaveAmountPackageAsync(new SaveAmountPackageRequest(
                null, wyBrand.Id, "宛伊1000元尊享提货包", 1000m, 880m, true, 10, "实付880享1000提货额度"));
            await assetService.SaveAmountPackageAsync(new SaveAmountPackageRequest(
                null, lyBrand.Id, "绿叶500元家庭提货包", 500m, 450m, true, 20, "实付450享500提货额度"));
        }

        var members = await memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 10));
        var lin = members.Items.FirstOrDefault(m => m.Name == "林清韵") ?? members.Items.FirstOrDefault();
        var zhou = members.Items.FirstOrDefault(m => m.Name == "周明轩") ?? lin;
        if (lin is null) return;

        // 幂等补齐初始充值（仅当余额与会员券均为 0 时）
        if (lin.Balance == 0m && lin.Coupon == 0m)
        {
            await assetService.RechargeAsync(new MemberRechargeRequest(lin.Id, "BALANCE", 500m, GiftCoupon: 200m, RealAmount: 500m, Remark: "UAT 演示充值余额+赠券", OperatorName: "admin"));
            await assetService.RechargeAsync(new MemberRechargeRequest(lin.Id, "VOUCHER", 0m, RuleId: rule100Id, Quantity: 3, Remark: "UAT 演示发放满减券", OperatorName: "admin"));
        }

        if (zhou is not null && zhou.Id != lin.Id && zhou.Balance == 0m && zhou.Coupon == 0m)
        {
            await assetService.RechargeAsync(new MemberRechargeRequest(zhou.Id, "COUPON", 300m, RealAmount: 280m, Remark: "UAT 演示直充会员券", OperatorName: "admin"));
        }

        // 幂等补齐三类示例权益
        var qtyRights = await assetService.ListQuantityRightsAsync();
        if (qtyRights.Count == 0)
        {
            await assetService.PurchaseQuantityRightAsync(new PurchaseQuantityRightRequest(
                lin.Id, lyBrand.Id, null, "绿叶洗护10件囤货卡", null, 10m, 260m, 260m, "UAT-QR-001", "UAT 示例数量权益", "admin"));
        }

        var amtRights = await assetService.ListAmountRightsAsync();
        if (amtRights.Count == 0)
        {
            await assetService.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
                lin.Id, wyBrand.Id, null, "宛伊1000元尊享提货包", 1000m, 880m, 880m, "UAT-AR-001", "UAT 示例金额权益包", "admin"));
        }

        var plans = await assetService.ListTargetPlansAsync();
        if (plans.Count == 0 && zhou is not null)
        {
            var planId = await assetService.CreateTargetPlanAsync(new CreateTargetPlanRequest(
                zhou.Id, wyBrand.Id, null, "宛伊累计满1000晋升钻石", 1000m, "WY-ZS", "UAT 示例目标升级计划", "admin"));
            await assetService.RecordTargetContributionAsync(new RecordTargetContributionRequest(planId, 420m, "UAT-INIT-001", "初始消费进度", "admin"));
        }

        logger.LogInformation("UAT 预置 R3.6 满减券规则、权益档位、金额权益包与初始充值/权益记录完成。");
    }

    private static async Task SeedDemoSalesOrdersAsync(
        IServiceProvider services,
        GoodsManagementService goodsService,
        MemberManagementService memberService,
        ILogger logger)
    {
        var sessionFactory = services.GetRequiredService<IPersistenceSessionFactory>();
        var writeCoordinator = services.GetRequiredService<IWriteCoordinator>();

        await using (var probe = await sessionFactory.CreateSessionAsync())
        {
            var existingOrders = await probe.ListSalesOrdersAsync();
            if (existingOrders.Count > 0)
            {
                return;
            }
        }

        var catalog = await goodsService.GetCatalogAsync();
        if (catalog.Products.Count == 0) return;

        var members = (await memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 10))).Items;
        var lin = members.FirstOrDefault(m => m.Name == "林清韵");
        var zhou = members.FirstOrDefault(m => m.Name == "周明轩");

        var p1 = catalog.Products.FirstOrDefault(p => p.Barcode == "6901001") ?? catalog.Products[0];
        var p2 = catalog.Products.FirstOrDefault(p => p.Barcode == "6901002") ?? p1;
        var p3 = catalog.Products.FirstOrDefault(p => p.Barcode == "6901003") ?? p1;
        var p4 = catalog.Products.FirstOrDefault(p => p.Barcode == "6902001") ?? p1;
        var p5 = catalog.Products.FirstOrDefault(p => p.Barcode == "6902002") ?? p1;
        var p6 = catalog.Products.FirstOrDefault(p => p.Barcode == "6903001") ?? p1;

        var specs = new (int DaysAgo, string No, MemberView? Member, (ProductView P, decimal Qty)[] Lines)[]
        {
            (14, "REQ202612100001", lin, [(p1, 3), (p4, 1)]),
            (11, "REQ202612130001", zhou, [(p2, 2), (p3, 3)]),
            (8,  "REQ202612160001", null, [(p5, 2), (p6, 2)]),
            (5,  "REQ202612190001", lin, [(p1, 2), (p5, 1), (p3, 2)]),
            (2,  "REQ202612220001", zhou, [(p4, 2), (p2, 3)]),
            (0,  "REQ202612240001", lin, [(p1, 4), (p6, 1), (p4, 1)])
        };

        await writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                foreach (var spec in specs)
                {
                    var payTimeUtc = DateTime.UtcNow.AddDays(-spec.DaysAgo).AddHours(-2);
                    var total = spec.Lines.Sum(l => l.P.SalePrice * l.Qty);
                    var cost = spec.Lines.Sum(l => l.P.PurchasePrice * l.Qty);
                    var order = SalesOrder.Create(
                        spec.No, $"UAT-{spec.No}",
                        spec.Member?.Name ?? "零售", spec.Member?.Id ?? 0L, spec.Member is not null,
                        SalesOrder.StatusPaid, cost, total, total, 0m, total, 0m, 0m,
                        total, total, 0m, 0m, 0m, "UAT 演示销售单（用于营销与财务看板）",
                        payTimeUtc, "admin", payTimeUtc);
                    await db.AddSalesOrderAsync(order, token);

                    var docNo = $"XS-{spec.No}";
                    var saleDoc = NexPOS.Domain.Inventory.InventoryDoc.Create(
                        docNo, NexPOS.Domain.Inventory.InventoryDoc.TypeSale, "admin",
                        $"UAT 演示销售出库（{spec.No}）", payTimeUtc);
                    var docQty = 0;
                    decimal docCost = 0m;

                    foreach (var (prod, qty) in spec.Lines)
                    {
                        var item = SalesOrderItem.Create(
                            spec.No, prod.Id, prod.BrandId, prod.Barcode, prod.Name,
                            prod.SalePrice, prod.SalePrice, prod.PurchasePrice, prod.SalePrice, 0m, qty,
                            prod.CategoryId, prod.CategoryName);
                        await db.AddSalesOrderItemAsync(item, token);

                        // 同步扣减库存、累加销量并写入 SALE 库存流水与 XS- 单据，确保进销存报表与库存流水闭环
                        await db.DeductStockAtomicallyAsync(prod.Id, qty, token);
                        await db.AdjustProductSalesAtomicallyAsync(prod.Id, (long)qty, token);
                        var latest = await db.FindProductByIdAsync(prod.Id, token);
                        var afterStock = latest is not null ? (int)latest.Stock : 0;
                        var unitCost = latest is not null && latest.AvgCostPrice > 0m ? latest.AvgCostPrice : prod.PurchasePrice;
                        var costImpact = NexPOS.Domain.Shared.PosMath.RoundHalfUp(-qty * unitCost);
                        await db.AddStockLogAsync(NexPOS.Domain.Inventory.StockLog.Create(
                            prod.Id, prod.Name, prod.Barcode, NexPOS.Domain.Inventory.InventoryDoc.TypeSale,
                            -qty, afterStock, spec.No, "收银台售出", "admin", unitCost, costImpact, payTimeUtc), token);
                        await db.AddInventoryDocItemAsync(NexPOS.Domain.Inventory.InventoryDocItem.Create(
                            docNo, prod.Id, prod.Name, prod.Barcode, -(int)qty, unitCost, afterStock + (int)qty, afterStock, payTimeUtc), token);
                        docQty += (int)qty;
                        docCost += unitCost * qty;
                    }

                    saleDoc.SetTotals(docQty, -NexPOS.Domain.Shared.PosMath.RoundHalfUp(docCost), payTimeUtc);
                    await db.AddInventoryDocAsync(saleDoc, token);

                    if (spec.Member is not null)
                    {
                        await db.ConsumeMemberAssetAtomicallyAsync(spec.Member.Id, total, 0m, payTimeUtc, token);
                    }

                    await db.AddSalesOrderPayAsync(SalesOrderPay.Create(
                        spec.No, "AGGREGATE", "微信支付", "WECHAT", total, total, 0m, payTimeUtc), token);
                }

                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        });

        logger.LogInformation("UAT 预置 6 笔近 15 天演示销售单完成。");
    }
}
