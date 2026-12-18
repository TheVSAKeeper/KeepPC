using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using BenchmarkDotNet.Running;
using KeepPC.Benchmarks;

if (args is ["--check-history"]) return HistoryBudget.Check();

// BenchmarkDotNet 0.15.8 cannot resolve the .NET 11 runtime moniker for its generated project.
var job = Job.ShortRun.WithToolchain(InProcessEmitToolchain.Instance).DontEnforcePowerPlan();
var config = DefaultConfig.Instance.AddJob(job);
var summaries = BenchmarkSwitcher.FromAssembly(typeof(MonitorBenchmarks).Assembly).Run(args.Length == 0 ? ["--filter", "*"] : args, config).ToArray();
return summaries.Length > 0 && summaries.All(s => s.Reports.Any() && s.Reports.All(r => r.Success)) ? 0 : 1;
