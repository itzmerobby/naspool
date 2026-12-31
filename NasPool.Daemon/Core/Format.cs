namespace NasPool.Core;

public static class Format
{
    public static string Size(long b) => b >= 1L << 30
        ? $"{b / (double)(1L << 30):0.0} GiB"
        : $"{b / (double)(1L << 20):0.0} MiB";
}
