using Xunit;

// WPF 限制同一 AppDomain 只能存在单个 System.Windows.Application 实例，
// 禁用 Desktop.Tests 程序集内并行执行，彻底消除多个 STA 测试线程并发创建 Application 或读写 Resources 的竞态。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
