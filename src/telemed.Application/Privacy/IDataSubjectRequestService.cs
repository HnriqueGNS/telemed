namespace telemed.Application.Privacy;

/// <summary>
/// Pedidos do titular (spec docs/specs/telas-do-paciente.md, decisão 7). Tudo opera na clínica do contexto atual.
/// Quem envia os avisos por e-mail é quem chama: os resultados trazem o destinatário quando há aviso a mandar.
/// </summary>
public interface IDataSubjectRequestService
{
    Task<IReadOnlyList<DataSubjectRequestInfo>> ListMineAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Abre um pedido de cópia ou de exclusão. Só um pedido aberto por tipo.</summary>
    Task<CreateRequestOutcome> CreateAsync(Guid userId, string type, CancellationToken ct = default);

    /// <summary>Pedidos da clínica para o admin; status nulo traz todos.</summary>
    Task<IReadOnlyList<DataSubjectRequestAdminInfo>> ListForClinicAsync(string? status, CancellationToken ct = default);

    /// <summary>
    /// Atende o pedido. Cópia: libera o download por 7 dias. Exclusão: anonimiza a conta (sai e-mail, senha, 2FA,
    /// telefone e sessões) e mantém nome, CPF, nascimento, aceites e auditoria.
    /// </summary>
    Task<ResolveOutcome> CompleteAsync(Guid requestId, Guid adminUserId, CancellationToken ct = default);

    /// <summary>Recusa o pedido com um motivo, que o paciente vê.</summary>
    Task<ResolveOutcome> RefuseAsync(Guid requestId, Guid adminUserId, string reason, CancellationToken ct = default);

    /// <summary>Cópia dos dados do próprio paciente, gerada na hora do download (nada fica guardado).</summary>
    Task<ExportOutcome> ExportAsync(Guid userId, Guid requestId, CancellationToken ct = default);
}

public sealed record DataSubjectRequestInfo(
    Guid Id,
    string Type,
    string Status,
    DateTime RequestedAt,
    DateTime DueAt,
    DateTime? ResolvedAt,
    string? RefusalReason,
    DateTime? ExportAvailableUntil);

public sealed record DataSubjectRequestAdminInfo(
    Guid Id,
    string Type,
    string Status,
    DateTime RequestedAt,
    DateTime DueAt,
    DateTime? ResolvedAt,
    Guid PatientUserId,
    string PatientName,
    string? PatientEmail);

public enum CreateRequestResult { Created, InvalidType, AlreadyOpen, InactiveAccount }

public sealed record CreateRequestOutcome(CreateRequestResult Result, DataSubjectRequestInfo? Request = null);

public enum ResolveResult { Done, NotFound, NotOpen, CopyStillOpen }

/// <param name="NotifyEmail">Para quem avisar (o e-mail de antes da anonimização, na exclusão).</param>
public sealed record ResolveOutcome(ResolveResult Result, string? Type = null, string? Status = null, string? NotifyEmail = null);

public enum ExportResult { Ok, NotFound, NotReady, Expired }

public sealed record ExportOutcome(ExportResult Result, PersonalDataExport? Data = null);

// A cópia é um arquivo para a própria pessoa ler: os nomes ficam em português no JSON.

public sealed record PersonalDataExport(
    DateTime GeradoEm,
    string Clinica,
    ExportConta Conta,
    ExportCadastro? Cadastro,
    IReadOnlyList<ExportConsentimento> Consentimentos,
    IReadOnlyList<ExportPedido> Pedidos,
    IReadOnlyList<ExportRegistro> RegistrosDeAcesso,
    ExportProntuario? Prontuario,
    IReadOnlyList<ExportDocumento> Documentos,
    IReadOnlyList<ExportPagamento> Pagamentos,
    string Observacao);

/// <summary>Cobrança de uma consulta (spec pagamentos). Valor em reais.</summary>
public sealed record ExportPagamento(DateTime Consulta, decimal Valor, string Situacao, string? Forma, DateTime? PagoEm, DateTime? DevolvidoEm);

public sealed record ExportConta(string Nome, string? Email, bool EmailConfirmado, string? Telefone, bool VerificacaoEmDuasEtapas);

public sealed record ExportCadastro(string Nome, string Cpf, DateOnly Nascimento, string? Telefone, DateTime CriadoEm);

public sealed record ExportConsentimento(string Versao, DateTime AceitoEm, string? IpDoAceite, DateTime? RevogadoEm, string? IpDaRevogacao);

public sealed record ExportPedido(string Tipo, string Situacao, DateTime PedidoEm, DateTime? RespondidoEm);

public sealed record ExportRegistro(DateTime Quando, string Acao, string? Ip);

/// <summary>Prontuário: resumo atual e evoluções finalizadas, sem rascunhos.</summary>
/// <summary>Receita, atestado ou pedido de exames assinado (o PDF se baixa pela conta, em Meus documentos).</summary>
public sealed record ExportDocumento(string Tipo, string Situacao, string Medico, DateTime Consulta, DateTime? AssinadoEm, DateTime? CanceladoEm);

public sealed record ExportProntuario(ExportResumoClinico? Resumo, IReadOnlyList<ExportEvolucao> Evolucoes);

public sealed record ExportResumoClinico(string? Alergias, string? Medicamentos, string? Problemas, string? Antecedentes, string AtualizadoPor, DateTime AtualizadoEm);

public sealed record ExportEvolucao(
    DateTime Consulta,
    string Tipo,
    string Medico,
    string? Subjetivo,
    string? Objetivo,
    string? Avaliacao,
    string? Plano,
    string? Cid10,
    DateTime? FinalizadaEm,
    IReadOnlyList<ExportAdendo> Adendos);

public sealed record ExportAdendo(DateTime Em, string Medico, string Texto);
