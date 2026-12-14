using System.Globalization;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

namespace Tuxedo.SourceGenerator.Benchmarks;

/// <summary>
/// Shared setup: 1000 raw values and the same 1000 values refined. Every
/// benchmark returns its accumulated result, so the JIT cannot delete the loop.
/// </summary>
public abstract class ValueFixture
{
    private readonly int[] _values = new int[1000];
    private readonly IsPositiveInt[] _refined = new IsPositiveInt[1000];

    [GlobalSetup]
    public void Setup()
    {
        for (var i = 0; i < _values.Length; i++)
        {
            _values[i] = i + 1;
            _refined[i] = IsPositiveInt.Parse(i + 1);
        }
    }

    protected int[] Values => _values;

    protected IsPositiveInt[] Refined => _refined;
}

/// <summary>
/// The cost of comparing refined values.
/// </summary>
[MemoryDiagnoser]
public class EqualityBenchmark : ValueFixture
{
    [Benchmark(Baseline = true)]
    public int RawEquality()
    {
        var matches = 0;
        for (var i = 1; i < Values.Length; i++)
        {
            matches += Values[i] == Values[i - 1] ? 1 : 0;
        }
        return matches;
    }

    [Benchmark]
    public int RefinedEquality()
    {
        var matches = 0;
        for (var i = 1; i < Refined.Length; i++)
        {
            matches += Refined[i] == Refined[i - 1] ? 1 : 0;
        }
        return matches;
    }
}

/// <summary>
/// The cost of hashing refined values.
/// </summary>
[MemoryDiagnoser]
public class HashBenchmark : ValueFixture
{
    [Benchmark(Baseline = true)]
    public int RawHash()
    {
        var sum = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            sum += Values[i].GetHashCode();
        }
        return sum;
    }

    [Benchmark]
    public int RefinedHash()
    {
        var sum = 0;
        for (var i = 0; i < Refined.Length; i++)
        {
            sum += Refined[i].GetHashCode();
        }
        return sum;
    }
}

/// <summary>
/// The cost of using refined values as set keys, and what a raw-value comparer
/// recovers.
/// </summary>
[MemoryDiagnoser]
public class HashSetBenchmark : ValueFixture
{
    /// <summary>
    /// A comparer that hashes the raw value instead of the generated
    /// HashCode.Combine over a nullable field.
    /// </summary>
    private sealed class PositiveIntComparer : EqualityComparer<IsPositiveInt>
    {
        public override bool Equals(IsPositiveInt left, IsPositiveInt right) =>
            left.Value == right.Value;

        public override int GetHashCode(IsPositiveInt value) => value.Value.GetHashCode();
    }

    [Benchmark(Baseline = true)]
    public int RawHashSet()
    {
        var set = new HashSet<int>();
        for (var i = 0; i < Values.Length; i++)
        {
            set.Add(Values[i]);
        }
        return set.Count;
    }

    [Benchmark]
    public int RefinedHashSet()
    {
        var set = new HashSet<IsPositiveInt>();
        for (var i = 0; i < Refined.Length; i++)
        {
            set.Add(Refined[i]);
        }
        return set.Count;
    }

    [Benchmark]
    public int RefinedHashSetWithComparer()
    {
        var set = new HashSet<IsPositiveInt>(new PositiveIntComparer());
        for (var i = 0; i < Refined.Length; i++)
        {
            set.Add(Refined[i]);
        }
        return set.Count;
    }
}

/// <summary>
/// Three structs of the same shape, differing only in how they hash. This
/// isolates the generated hash function from everything else about a refined
/// type.
/// </summary>
[MemoryDiagnoser]
public class HashingCostBenchmark
{
    [StructLayout(LayoutKind.Auto)]
    private struct CombineOverNullable : IEquatable<CombineOverNullable>
    {
        private readonly int? _value;

        public CombineOverNullable(int value) => _value = value;

        public bool Equals(CombineOverNullable other) => Nullable.Equals(_value, other._value);

        public override bool Equals(object? obj) =>
            obj is CombineOverNullable other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_value);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct DirectOverNullable : IEquatable<DirectOverNullable>
    {
        private readonly int? _value;

        public DirectOverNullable(int value) => _value = value;

        public bool Equals(DirectOverNullable other) => Nullable.Equals(_value, other._value);

        public override bool Equals(object? obj) =>
            obj is DirectOverNullable other && Equals(other);

        public override int GetHashCode() => _value?.GetHashCode() ?? 0;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct DirectOverRaw : IEquatable<DirectOverRaw>
    {
        private readonly int _value;
        private readonly bool _isValid;

        public DirectOverRaw(int value)
        {
            _value = value;
            _isValid = true;
        }

        public bool Equals(DirectOverRaw other) =>
            _isValid && other._isValid && _value == other._value;

        public override bool Equals(object? obj) => obj is DirectOverRaw other && Equals(other);

        public override int GetHashCode() => _value.GetHashCode();
    }

    private readonly int[] _values = new int[1000];
    private CombineOverNullable[] _combine = [];
    private DirectOverNullable[] _directNullable = [];
    private DirectOverRaw[] _directRaw = [];

    [GlobalSetup]
    public void Setup()
    {
        for (var i = 0; i < _values.Length; i++)
        {
            _values[i] = i + 1;
        }

        _combine = new CombineOverNullable[_values.Length];
        _directNullable = new DirectOverNullable[_values.Length];
        _directRaw = new DirectOverRaw[_values.Length];

        for (var i = 0; i < _values.Length; i++)
        {
            _combine[i] = new CombineOverNullable(_values[i]);
            _directNullable[i] = new DirectOverNullable(_values[i]);
            _directRaw[i] = new DirectOverRaw(_values[i]);
        }
    }

    [Benchmark(Baseline = true)]
    public int CombineOverNullableHash()
    {
        var sum = 0;
        for (var i = 0; i < _combine.Length; i++)
        {
            sum += _combine[i].GetHashCode();
        }
        return sum;
    }

    [Benchmark]
    public int DirectOverNullableHash()
    {
        var sum = 0;
        for (var i = 0; i < _directNullable.Length; i++)
        {
            sum += _directNullable[i].GetHashCode();
        }
        return sum;
    }

    [Benchmark]
    public int DirectOverRawHash()
    {
        var sum = 0;
        for (var i = 0; i < _directRaw.Length; i++)
        {
            sum += _directRaw[i].GetHashCode();
        }
        return sum;
    }
}

/// <summary>
/// The cost of creating refined values.
/// </summary>
[MemoryDiagnoser]
public class ParseBenchmark : ValueFixture
{
    [Benchmark(Baseline = true)]
    public int ReadRaw()
    {
        var sum = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            sum += Values[i];
        }
        return sum;
    }

    [Benchmark]
    public int Parse()
    {
        var sum = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            sum += IsPositiveInt.Parse(Values[i]).Value;
        }
        return sum;
    }

    [Benchmark]
    public int TryParse()
    {
        var sum = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            if (IsPositiveInt.TryParse(Values[i], out var value, out _))
            {
                sum += value.Value;
            }
        }
        return sum;
    }

    [Benchmark]
    public int ImplicitConversion()
    {
        var sum = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            IsPositiveInt value = Values[i];
            sum += value.Value;
        }
        return sum;
    }
}

/// <summary>
/// The cost of writing refined values out as text.
/// </summary>
[MemoryDiagnoser]
public class ToStringBenchmark : ValueFixture
{
    [Benchmark(Baseline = true)]
    public int RawToString()
    {
        var length = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            length += Values[i].ToString(CultureInfo.InvariantCulture).Length;
        }
        return length;
    }

    [Benchmark]
    public int RefinedToString()
    {
        var length = 0;
        for (var i = 0; i < Refined.Length; i++)
        {
            length += Refined[i].ToString(CultureInfo.InvariantCulture).Length;
        }
        return length;
    }
}
