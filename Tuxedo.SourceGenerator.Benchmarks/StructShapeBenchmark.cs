using BenchmarkDotNet.Attributes;

namespace Tuxedo.SourceGenerator.Benchmarks;

/// <summary>
/// An alternative-value refinement, written three ways, so the effect of each
/// generated member can be attributed to that member. The first shape is what
/// Tuxedo used to emit, the third is what it emits now.
/// </summary>
[MemoryDiagnoser]
public class StructShapeBenchmark
{
    /// <summary>
    /// Nullable alternative field, <c>HashCode.Combine</c> over both fields.
    /// </summary>
    private struct CombineOverNullable : IEquatable<CombineOverNullable>
    {
        private readonly string? _value;
        private readonly Guid? _altValue;

        public CombineOverNullable(string value, Guid altValue)
        {
            _value = value;
            _altValue = altValue;
        }

        public bool Equals(CombineOverNullable other) =>
            Nullable.Equals(_value, other._value) && Nullable.Equals(_altValue, other._altValue);

        public override bool Equals(object? obj) =>
            obj is CombineOverNullable other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_value, _altValue);
    }

    /// <summary>
    /// Nullable alternative field, the two field hashes xored together.
    /// </summary>
    private struct XorOverNullable : IEquatable<XorOverNullable>
    {
        private readonly string? _value;
        private readonly Guid? _altValue;

        public XorOverNullable(string value, Guid altValue)
        {
            _value = value;
            _altValue = altValue;
        }

        public bool Equals(XorOverNullable other) =>
            Nullable.Equals(_value, other._value) && Nullable.Equals(_altValue, other._altValue);

        public override bool Equals(object? obj) => obj is XorOverNullable other && Equals(other);

        public override int GetHashCode() =>
            (_value?.GetHashCode() ?? 0) ^ (_altValue?.GetHashCode() ?? 0);
    }

    /// <summary>
    /// Plain alternative field, the two field hashes xored together. This is the
    /// shape the generator produces today.
    /// </summary>
    private struct XorOverPlain : IEquatable<XorOverPlain>
    {
        private readonly string? _value;
        private readonly Guid _altValue;

        public XorOverPlain(string value, Guid altValue)
        {
            _value = value;
            _altValue = altValue;
        }

        public bool Equals(XorOverPlain other) =>
            Nullable.Equals(_value, other._value) && Nullable.Equals(_altValue, other._altValue);

        public override bool Equals(object? obj) => obj is XorOverPlain other && Equals(other);

        public override int GetHashCode() => (_value?.GetHashCode() ?? 0) ^ _altValue.GetHashCode();
    }

    private CombineOverNullable[] _combineOverNullable = [];
    private XorOverNullable[] _xorOverNullable = [];
    private XorOverPlain[] _xorOverPlain = [];

    [GlobalSetup]
    public void Setup()
    {
        var guids = new Guid[1000];
        for (var i = 0; i < guids.Length; i++)
        {
            guids[i] = Guid.NewGuid();
        }

        _combineOverNullable = new CombineOverNullable[guids.Length];
        _xorOverNullable = new XorOverNullable[guids.Length];
        _xorOverPlain = new XorOverPlain[guids.Length];

        for (var i = 0; i < guids.Length; i++)
        {
            var text = guids[i].ToString();
            _combineOverNullable[i] = new CombineOverNullable(text, guids[i]);
            _xorOverNullable[i] = new XorOverNullable(text, guids[i]);
            _xorOverPlain[i] = new XorOverPlain(text, guids[i]);
        }
    }

    [Benchmark(Baseline = true)]
    public int CombineOverNullableHash()
    {
        var sum = 0;
        for (var i = 0; i < _combineOverNullable.Length; i++)
        {
            sum += _combineOverNullable[i].GetHashCode();
        }

        return sum;
    }

    [Benchmark]
    public int XorOverNullableHash()
    {
        var sum = 0;
        for (var i = 0; i < _xorOverNullable.Length; i++)
        {
            sum += _xorOverNullable[i].GetHashCode();
        }

        return sum;
    }

    [Benchmark]
    public int XorOverPlainHash()
    {
        var sum = 0;
        for (var i = 0; i < _xorOverPlain.Length; i++)
        {
            sum += _xorOverPlain[i].GetHashCode();
        }

        return sum;
    }

    [Benchmark]
    public int CombineOverNullableHashSetAdd()
    {
        var set = new HashSet<CombineOverNullable>();
        for (var i = 0; i < _combineOverNullable.Length; i++)
        {
            set.Add(_combineOverNullable[i]);
        }

        return set.Count;
    }

    [Benchmark]
    public int XorOverNullableHashSetAdd()
    {
        var set = new HashSet<XorOverNullable>();
        for (var i = 0; i < _xorOverNullable.Length; i++)
        {
            set.Add(_xorOverNullable[i]);
        }

        return set.Count;
    }

    [Benchmark]
    public int XorOverPlainHashSetAdd()
    {
        var set = new HashSet<XorOverPlain>();
        for (var i = 0; i < _xorOverPlain.Length; i++)
        {
            set.Add(_xorOverPlain[i]);
        }

        return set.Count;
    }

    [Benchmark]
    public int CombineOverNullableCopy()
    {
        var copy = new CombineOverNullable[_combineOverNullable.Length];
        Array.Copy(_combineOverNullable, copy, _combineOverNullable.Length);
        return copy.Length;
    }

    [Benchmark]
    public int XorOverPlainCopy()
    {
        var copy = new XorOverPlain[_xorOverPlain.Length];
        Array.Copy(_xorOverPlain, copy, _xorOverPlain.Length);
        return copy.Length;
    }
}
