namespace NasPool.InternalServiceProtocol;

public sealed record ProcedureCall<TParams>(string InvocationId, string Procedure, TParams Params) : Message("pcc");