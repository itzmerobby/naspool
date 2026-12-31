namespace NasPool.InternalServiceProtocol;

/// <summary>Reply to a <see cref="Ping"/>, echoing its sequence number.</summary>
public sealed record Pong(long Sequence) : Message("pong");
