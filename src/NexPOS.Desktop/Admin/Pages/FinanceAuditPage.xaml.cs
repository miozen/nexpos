using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// FM-08 财务审计统一容器页：整合「毛利快照审计」与「收银风险审计」为两个独立页签，完整保留各自业务逻辑与订单详情穿透。
/// </summary>
public partial class FinanceAuditPage : UserControl, IAdminPage
{
    private readonly GrossMarginAuditPage _grossMarginPage;
    private readonly RiskRadarPage _riskRadarPage;

    public FinanceAuditPage(
        FinanceAnalyticsService finance,
        OrderQueryService orderQuery,
        OrderRefundService orderRefund,
        ReceiptPrintCoordinator receiptPrint,
        CurrentUserSession session)
    {
        InitializeComponent();
        _grossMarginPage = new GrossMarginAuditPage(finance, orderQuery, orderRefund, receiptPrint, session);
        _riskRadarPage = new RiskRadarPage(finance, orderQuery, orderRefund, receiptPrint, session);
        GrossMarginHost.Content = _grossMarginPage;
        RiskRadarHost.Content = _riskRadarPage;
    }

    public string PageKey => AdminMenuTreeBuilder.KeyFinanceAudit;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store)
    {
        _grossMarginPage.SaveState(store);
        _riskRadarPage.SaveState(store);
    }
    public void DisposePage()
    {
        _grossMarginPage.DisposePage();
        _riskRadarPage.DisposePage();
    }
}
