namespace NasPool.Core;

/// <summary>An error that maps directly to an HTTP status code.</summary>
public sealed class PoolException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
