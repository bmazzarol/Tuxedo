using System;
using System.Runtime.CompilerServices;
using BenchmarkDotNet.Running;

namespace Tuxedo.SourceGenerator.Benchmarks;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Contains("--compile-time"))
        {
            CompileTimeProbe.Run();
        }

        if (args.Contains("--sizes"))
        {
            PrintSizes();
        }

        if (args.Contains("--compile-time") || args.Contains("--sizes"))
        {
            return;
        }

        // Passing args through lets --filter and -j work as documented.
        BenchmarkRunner.Run(typeof(EqualityBenchmark), null, args);
        BenchmarkRunner.Run(typeof(HashBenchmark), null, args);
        BenchmarkRunner.Run(typeof(HashSetBenchmark), null, args);
        BenchmarkRunner.Run(typeof(HashingCostBenchmark), null, args);
        BenchmarkRunner.Run(typeof(ParseBenchmark), null, args);
        BenchmarkRunner.Run(typeof(ToStringBenchmark), null, args);
        BenchmarkRunner.Run(typeof(OutputShapeBenchmark), null, args);
        BenchmarkRunner.Run(typeof(StructShapeBenchmark), null, args);
        BenchmarkRunner.Run(typeof(HashDistributionBenchmark), null, args);
    }

    private static void PrintSizes()
    {
        Console.WriteLine("type                             | bytes");
        Console.WriteLine("---------------------------------|------:");
        Console.WriteLine($"int                              | {Unsafe.SizeOf<int>()}");
        Console.WriteLine($"refined int (IsPositiveInt)      | {Unsafe.SizeOf<IsPositiveInt>()}");
        Console.WriteLine($"string                           | {Unsafe.SizeOf<string>()}");
        Console.WriteLine(
            $"refined string (IsNonEmptyString)  | {Unsafe.SizeOf<IsNonEmptyString>()}"
        );
        Console.WriteLine($"Guid                             | {Unsafe.SizeOf<Guid>()}");
        Console.WriteLine(
            $"refined Guid (IsValidGuidString)   | {Unsafe.SizeOf<IsValidGuidString>()}"
        );
        Console.WriteLine($"(int, int)                       | {Unsafe.SizeOf<(int, int)>()}");
        Console.WriteLine($"refined tuple (SafeRange)        | {Unsafe.SizeOf<SafeRange>()}");
    }
}
