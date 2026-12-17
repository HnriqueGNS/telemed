using telemed.Domain.Common;

namespace telemed.Domain.Entities;

/// <summary>
/// Evolução de uma consulta (SOAP), escrita pelo médico dela. Rascunho até ser finalizada; finalizada, não muda:
/// correções viram adendos. Todo texto clínico é cifrado no banco.
/// </summary>
public class ClinicalNote : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid PatientId { get; set; }
    public Guid DoctorId { get; set; }
    /// <summary>Uma evolução por consulta.</summary>
    public Guid AppointmentId { get; set; }
    public string Status { get; set; } = ClinicalNoteStatuses.Draft;
    public string? Subjective { get; set; }
    public string? Objective { get; set; }
    public string? Assessment { get; set; }
    public string? Plan { get; set; }
    /// <summary>CID-10 em maiúsculas (ex.: J06.9).</summary>
    public string? Cid10 { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinalizedAt { get; set; }
}

public static class ClinicalNoteStatuses
{
    public const string Draft = "draft";
    public const string Final = "final";
}

/// <summary>Correção ou complemento de uma evolução finalizada. Não é editado nem apagado.</summary>
public class ClinicalAddendum : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid NoteId { get; set; }
    public Guid DoctorId { get; set; }
    public string Text { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Versão do resumo clínico do paciente. Cada gravação cria uma linha; a atual é a mais recente.</summary>
public class ClinicalSummary : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid PatientId { get; set; }
    public Guid DoctorId { get; set; }
    public string? Allergies { get; set; }
    public string? Medications { get; set; }
    public string? Problems { get; set; }
    public string? History { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
