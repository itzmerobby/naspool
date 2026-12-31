namespace NasPool.InternalServiceProtocol;

/// <summary>Keepalive for a session. The receiver answers with a <see cref="Pong"/>.</summary>
public sealed record Ping(long Sequence) : Message("ping");
