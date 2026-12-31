namespace NasPool.InternalServiceProtocol;

public sealed record ProcedureCallAcknowledged<TParams>(string InvocationId) : Message("pcca");