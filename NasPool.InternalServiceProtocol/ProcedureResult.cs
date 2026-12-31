namespace NasPool.InternalServiceProtocol;

public sealed record ProcedureResult<TData>(string InvocationId, TData Data) : Message("pcr");