namespace NasPool.InternalServiceProtocol;

/// <summary>Client request to end the session.</summary>
public sealed record ClientEndSession() : Message("ces");
