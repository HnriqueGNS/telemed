namespace telemed.Application.Exceptions;

/// <summary>
/// Lançada quando uma operação tentaria ler ou gravar dados fora da clínica do usuário atual,
/// ou quando não há clínica no contexto para uma entidade isolada por clínica.
/// </summary>
public sealed class TenantIsolationException(string message) : InvalidOperationException(message);
