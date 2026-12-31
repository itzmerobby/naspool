namespace NasPool.InternalServiceProtocol;

/// <summary>Daemon notification or request to end the session.</summary>
public sealed record DaemonEndSession() : Message("des");
