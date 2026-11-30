using BenchmarkDotNet.Running;
using MiniSQL.Benchmarks;

// dotnet run -c Release --project MiniSQL.Benchmarks -- --hit-ratio
if (args.Contains("--hit-ratio"))
{
    HitRatioReport.Run();
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(InsertBenchmarks).Assembly).Run(args);
