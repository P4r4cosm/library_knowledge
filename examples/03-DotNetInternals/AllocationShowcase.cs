using System.Buffers;

namespace DotNetInternals;

public static class AllocationShowcase
{
    /// <summary>
    /// Наивный парсинг: порождает 3-4 временные строки и массив string[] на КАЖДЫЙ вызов.
    /// </summary>
    public static bool TryExtractOrderIdNaive(string path, out long orderId)
    {
        orderId = 0;
        const string prefix = "/api/v1/orders/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var tail = path.Substring(prefix.Length).TrimEnd('/');
        return long.TryParse(tail, out orderId);
    }

    /// <summary>
    /// Zero-Allocation парсинг через ReadOnlySpan&lt;char&gt;: 0 байт в Managed Heap!
    /// </summary>
    public static bool TryExtractOrderIdSpan(ReadOnlySpan<char> path, out long orderId)
    {
        const string prefix = "/api/v1/orders/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            orderId = 0;
            return false;
        }

        ReadOnlySpan<char> tail = path[prefix.Length..].TrimEnd('/');
        return long.TryParse(tail, out orderId);
    }

    /// <summary>
    /// Пример безопасной аренды временного буфера из ArrayPool без нагрузки на LOH / GC.
    /// </summary>
    public static int CountNewLinesPooled(Stream stream, int chunkSize = 16_384)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(chunkSize);
        try
        {
            // КРИТИЧНО: обрезаем до запрошенного размера, т.к. Rent возвращает массив >= chunkSize!
            Span<byte> buffer = rented.AsSpan(0, chunkSize);
            int lines = 0;
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                lines += buffer[..read].Count((byte)'\n');
            }
            return lines;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: false);
        }
    }

    /// <summary>
    /// Чистая доменная логика с TimeProvider (.NET 8-10) вместо DateTime.UtcNow для 100% тестируемости.
    /// </summary>
    public static decimal CalculateFridayDiscount(decimal total, TimeProvider time) =>
        time.GetUtcNow().DayOfWeek == DayOfWeek.Friday
            ? Math.Round(total * 0.15m, 2)
            : 0m;
}
