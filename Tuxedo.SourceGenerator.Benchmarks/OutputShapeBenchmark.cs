using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Tuxedo.SourceGenerator.Benchmarks;

/// <summary>
/// The same refined shape written two ways, so the cost of a single generated
/// member can be attributed to that member. A hash of 1000 values is the unit
/// of measurement, matching the other benchmarks in this project.
/// </summary>
[MemoryDiagnoser]
public class OutputShapeBenchmark
{
    /// <summary>
    /// The shape the generator used to emit: HashCode.Combine over the field.
    /// </summary>
    private struct CombineHashShape : IEquatable<CombineHashShape>
    {
        private readonly int? _value;

        public CombineHashShape(int value) => _value = value;

        public bool Equals(CombineHashShape other) => Nullable.Equals(_value, other._value);

        public override bool Equals(object? obj) => obj is CombineHashShape other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_value);

        public override string ToString() =>
            _value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>
    /// The shape the generator emits now: the raw value's own hash code.
    /// </summary>
    private struct GeneratedShape : IEquatable<GeneratedShape>
    {
        private readonly int? _value;

        public GeneratedShape(int value) => _value = value;

        public bool Equals(GeneratedShape other) => Nullable.Equals(_value, other._value);

        public override bool Equals(object? obj) => obj is GeneratedShape other && Equals(other);

        public override int GetHashCode() => _value?.GetHashCode() ?? 0;

        public override string ToString() =>
            _value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private CombineHashShape[] _combine = [];
    private GeneratedShape[] _generated = [];

    [GlobalSetup]
    public void Setup()
    {
        _combine = new CombineHashShape[1000];
        _generated = new GeneratedShape[1000];

        for (var i = 0; i < 1000; i++)
        {
            _combine[i] = new CombineHashShape(i + 1);
            _generated[i] = new GeneratedShape(i + 1);
        }
    }

    [Benchmark(Baseline = true)]
    public int CombineHash()
    {
        var sum = 0;
        for (var i = 0; i < _combine.Length; i++)
        {
            sum += _combine[i].GetHashCode();
        }
        return sum;
    }

    [Benchmark]
    public int GeneratedHash()
    {
        var sum = 0;
        for (var i = 0; i < _generated.Length; i++)
        {
            sum += _generated[i].GetHashCode();
        }
        return sum;
    }

    [Benchmark]
    public int CombineHashSetAdd()
    {
        var set = new HashSet<CombineHashShape>();
        for (var i = 0; i < _combine.Length; i++)
        {
            set.Add(_combine[i]);
        }
        return set.Count;
    }

    [Benchmark]
    public int GeneratedHashSetAdd()
    {
        var set = new HashSet<GeneratedShape>();
        for (var i = 0; i < _generated.Length; i++)
        {
            set.Add(_generated[i]);
        }
        return set.Count;
    }
}
