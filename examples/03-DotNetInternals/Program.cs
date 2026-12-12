using DotNetInternals;

const int iterations = 100_000;
const string samplePath = "/api/v1/orders/987654321/";

// Прогрев JIT
AllocationShowcase.TryExtractOrderIdNaive(samplePath, out _);
AllocationShowcase.TryExtractOrderIdSpan(samplePath, out _);

long beforeNaive = GC.GetAllocatedBytesForCurrentThread();
long sum1 = 0;
for (int i = 0; i < iterations; i++)
{
    if (AllocationShowcase.TryExtractOrderIdNaive(samplePath, out var id)) sum1 += id;
}
long naiveBytes = GC.GetAllocatedBytesForCurrentThread() - beforeNaive;

long beforeSpan = GC.GetAllocatedBytesForCurrentThread();
long sum2 = 0;
for (int i = 0; i < iterations; i++)
{
    if (AllocationShowcase.TryExtractOrderIdSpan(samplePath, out var id)) sum2 += id;
}
long spanBytes = GC.GetAllocatedBytesForCurrentThread() - beforeSpan;

Console.WriteLine($"Iterations: {iterations:N0} (checksum ok: {sum1 == sum2})");
Console.WriteLine($"Naive Substring/TrimEnd allocated: {naiveBytes:N0} bytes");
Console.WriteLine($"ReadOnlySpan<char> allocated:      {spanBytes:N0} bytes");

// Демонстрация ловушки множественной итерации IEnumerable<T>
int factoryCalls = 0;
IEnumerable<Guid> lazyIds = Enumerable.Range(1, 3).Select(_ =>
{
    factoryCalls++;
    return Guid.CreateVersion7();
});

_ = lazyIds.Any();
_ = lazyIds.Count();
_ = lazyIds.ToList();
Console.WriteLine($"IEnumerable<T> (3 elements) enumerated 3 times -> factory ran {factoryCalls} times!");
