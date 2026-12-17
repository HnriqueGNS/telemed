using telemed.Domain.Common;

namespace telemed.Domain.Entities;

/// <summary>
/// Receita, atestado ou pedido de exames emitido pelo médico numa consulta (spec documentos).
/// O conteúdo (JSON) e o PDF assinado são gravados cifrados.
/// </summary>
public class MedicalDocument : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid PatientId { get; set; }
    public Guid DoctorId { get; set; }
    public Guid AppointmentId { get; set; }

    /// <summary>Um de <see cref="MedicalDocumentTypes"/>.</summary>
    public string Type { get; set; } = default!;

    /// <summary>Um de <see cref="MedicalDocumentStatuses"/>.</summary>
    public string Status { get; set; } = MedicalDocumentStatuses.Pending;

    /// <summary>Conteúdo em JSON (itens da receita, dados do atestado ou exames). Cifrado.</summary>
    public string Content { get; set; } = default!;

    /// <summary>Código de verificação pública (80 bits aleatórios, sem dado pessoal).</summary>
    public string VerificationCode { get; set; } = default!;

    /// <summary>PDF assinado em Base64. Cifrado. Nulo até a assinatura.</summary>
    public string? SignedPdf { get; set; }

    /// <summary>SHA-256 (hex) do PDF assinado, mostrado na verificação pública.</summary>
    public string? PdfSha256 { get; set; }

    /// <summary>Nome do titular do certificado que assinou.</summary>
    public string? SignerName { get; set; }

    /// <summary>Assinatura de desenvolvimento (não ICP-Brasil).</summary>
    public bool TestSignature { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SignedAt { get; set; }

    /// <summary>Motivo do cancelamento. Cifrado.</summary>
    public string? CancelReason { get; set; }
    public DateTime? CancelledAt { get; set; }
}

public static class MedicalDocumentTypes
{
    public const string Prescription = "prescription";
    public const string Certificate = "certificate";
    public const string ExamRequest = "exam_request";
    public static readonly string[] All = [Prescription, Certificate, ExamRequest];
}

public static class MedicalDocumentStatuses
{
    /// <summary>Criado, aguardando a assinatura. Só o autor vê.</summary>
    public const string Pending = "pending";
    public const string Signed = "signed";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// Ida ao PSC para assinar um documento: guarda o state (como hash) e o code_verifier do PKCE (cifrado) até a volta.
/// Vale 10 minutos e é usada uma vez.
/// </summary>
public class SignatureSession : ITenantEntity
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid UserId { get; set; }

    /// <summary>SHA-256 (hex) do state enviado ao PSC.</summary>
    public string StateHash { get; set; } = default!;

    /// <summary>code_verifier do PKCE. Cifrado.</summary>
    public string CodeVerifier { get; set; } = default!;

    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}
