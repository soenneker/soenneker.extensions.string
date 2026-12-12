using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using New = Soenneker.Extensions.String.StringExtension;
using Old = Baseline.Soenneker.Extensions.String.StringExtension;

[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory), CategoriesColumn]
public class StringFilteringBenchmarks
{
    [Params(16, 4096, 30000)]
    public int Length { get; set; }

    private string _single = null!, _dense = null!, _sparseFields = null!, _paddedFields = null!, _fullFields = null!;

    [GlobalSetup]
    public void Setup()
    {
        _single = "a " + new string('a', Length - 2);
        _dense = string.Concat(Enumerable.Repeat("ab c", Length / 4));
        _sparseFields = "first," + new string(',', Length) + "last";
        _paddedFields = "first," + string.Concat(Enumerable.Repeat(" ,", Length / 2)) + "last";
        _fullFields = string.Concat(Enumerable.Repeat("abc,", Length / 4));
    }

    [Benchmark(Baseline = true), BenchmarkCategory("SingleRemoval")]
    public string? SingleOld() => Old.RemoveAllChar(_single, ' ');

    [Benchmark, BenchmarkCategory("SingleRemoval")]
    public string? SingleNew() => New.RemoveAllChar(_single, ' ');

    [Benchmark(Baseline = true), BenchmarkCategory("DenseWhitespace")]
    public string? DenseOld() => Old.RemoveWhiteSpace(_dense);

    [Benchmark, BenchmarkCategory("DenseWhitespace")]
    public string? DenseNew() => New.RemoveWhiteSpace(_dense);

    [Benchmark(Baseline = true), BenchmarkCategory("EmptyFields")]
    public List<string> EmptyOld() => Old.FromCommaSeparatedToList(_sparseFields);

    [Benchmark, BenchmarkCategory("EmptyFields")]
    public List<string> EmptyNew() => New.FromCommaSeparatedToList(_sparseFields);

    [Benchmark(Baseline = true), BenchmarkCategory("PaddedFields")]
    public List<string> PaddedOld() => Old.FromCommaSeparatedToList(_paddedFields);

    [Benchmark, BenchmarkCategory("PaddedFields")]
    public List<string> PaddedNew() => New.FromCommaSeparatedToList(_paddedFields);

    [Benchmark(Baseline = true), BenchmarkCategory("FullFields")]
    public List<string> FullOld() => Old.FromCommaSeparatedToList(_fullFields);

    [Benchmark, BenchmarkCategory("FullFields")]
    public List<string> FullNew() => New.FromCommaSeparatedToList(_fullFields);
}
