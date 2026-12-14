using BenchmarkDotNet.Attributes;

namespace Tuxedo.SourceGenerator.Benchmarks;

/// <summary>
/// Does hashing a refined type on its raw value alone cause collisions?
/// HashCode.Combine mixes the value, a raw hash does not, so the interesting
/// case is a set of raw values that line up with the bucket size.
/// </summary>
[MemoryDiagnoser]
public class HashDistributionBenchmark
{
    private struct CombinedHash : IEquatable<CombinedHash>
    {
        private readonly int? _value;

        public CombinedHash(int value) => _value = value;

        public bool Equals(CombinedHash other) => Nullable.Equals(_value, other._value);

        public override bool Equals(object? obj) => obj is CombinedHash other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_value);
    }

    private struct RawHash : IEquatable<RawHash>
    {
        private readonly int? _value;

        public RawHash(int value) => _value = value;

        public bool Equals(RawHash other) => Nullable.Equals(_value, other._value);

        public override bool Equals(object? obj) => obj is RawHash other && Equals(other);

        public override int GetHashCode() => _value?.GetHashCode() ?? 0;
    }

    private CombinedHash[] _sequentialCombined = [];
    private RawHash[] _sequentialRaw = [];
    private CombinedHash[] _spacedCombined = [];
    private RawHash[] _spacedRaw = [];

    [GlobalSetup]
    public void Setup()
    {
        // Values 1..1000, and values that are all multiples of 1024.
        var sequential = Enumerable.Range(1, 1000).ToArray();
        var spaced = Enumerable.Range(1, 1000).Select(i => i * 1024).ToArray();

        _sequentialCombined = sequential.Select(v => new CombinedHash(v)).ToArray();
        _sequentialRaw = sequential.Select(v => new RawHash(v)).ToArray();
        _spacedCombined = spaced.Select(v => new CombinedHash(v)).ToArray();
        _spacedRaw = spaced.Select(v => new RawHash(v)).ToArray();
    }

    private static int AddAll<T>(IEnumerable<T> values)
    {
        var set = new HashSet<T>();
        foreach (var value in values)
        {
            set.Add(value);
        }
        return set.Count;
    }

    [Benchmark(Baseline = true)]
    public int SequentialCombined() => AddAll(_sequentialCombined);

    [Benchmark]
    public int SequentialRaw() => AddAll(_sequentialRaw);

    [Benchmark]
    public int SpacedCombined() => AddAll(_spacedCombined);

    [Benchmark]
    public int SpacedRaw() => AddAll(_spacedRaw);
}
