namespace NasPool.InternalServiceProtocol;

public sealed record ProcedureCompletion<TParams>(string InvocationId) : Message("pcd");