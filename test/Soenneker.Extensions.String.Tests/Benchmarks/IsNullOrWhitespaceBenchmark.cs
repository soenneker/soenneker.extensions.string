using BenchmarkDotNet.Attributes;

namespace Soenneker.Extensions.String.Tests.Benchmarks;

[MemoryDiagnoser]
public class IsNullOrWhiteSpaceBenchmark
{
    private string _value = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        _value = "3435";
    }

    [Benchmark(Baseline =true)]
    public bool IsNullOrEmptyBuiltIn()
    {
        return string.IsNullOrWhiteSpace(_value);
    }

    [Benchmark]
    public bool IsNullOrEmpty()
    {
        return _value.IsNullOrWhiteSpace();
    }
}