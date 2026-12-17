namespace telemed.Application.ClinicalRecords;

/// <summary>
/// Prontuário (spec prontuario). Só o médico com vínculo com o paciente (consulta realizada ou ativa) lê e escreve;
/// sem vínculo, o resultado é NotFound. Rascunhos só o autor vê.
/// </summary>
public interface IClinicalRecordService
{
    Task<RecordResult<RecordInfo>> GetRecordAsync(Guid patientId, CancellationToken ct = default);
    Task<RecordResult<SummaryInfo>> SaveSummaryAsync(Guid patientId, SummaryData data, CancellationToken ct = default);

    /// <summary>Evolução da consulta para o médico dela; Value nulo quando ainda não existe.</summary>
    Task<RecordResult<NoteInfo?>> GetNoteAsync(Guid appointmentId, CancellationToken ct = default);
    Task<RecordResult<NoteInfo>> SaveNoteAsync(Guid appointmentId, NoteData data, CancellationToken ct = default);
    Task<RecordResult<NoteInfo>> FinalizeNoteAsync(Guid appointmentId, CancellationToken ct = default);
    Task<RecordResult<AddendumInfo>> AddAddendumAsync(Guid noteId, string text, CancellationToken ct = default);

    /// <summary>Para a cópia dos dados do próprio paciente: resumo atual e evoluções finalizadas, sem rascunhos.</summary>
    Task<PatientRecordExport> ExportAsync(Guid patientId, CancellationToken ct = default);
}

public enum RecordError
{
    None,
    NotFound,
    /// <summary>Evolução finalizada: não muda mais.</summary>
    Finalized,
    /// <summary>Consulta cancelada, com falta ou que ainda não começou (antes de 15 min do início).</summary>
    NotWritable,
    /// <summary>Finalizar sem nenhum campo SOAP preenchido.</summary>
    Empty,
    InvalidCid,
    /// <summary>Adendo só em evolução finalizada.</summary>
    NotFinalized,
    Conflict,
}

public sealed record RecordResult<T>(RecordError Error, T Value = default!)
{
    public bool Ok => Error == RecordError.None;
}

public sealed record NoteData(string? Subjective, string? Objective, string? Assessment, string? Plan, string? Cid10);

public sealed record SummaryData(string? Allergies, string? Medications, string? Problems, string? History);

public sealed record RecordInfo(Guid PatientId, string PatientName, DateOnly BirthDate, SummaryInfo? Summary, IReadOnlyList<NoteInfo> Notes);

public sealed record SummaryInfo(string? Allergies, string? Medications, string? Problems, string? History, string DoctorName, DateTime UpdatedAt);

public sealed record NoteInfo(
    Guid Id,
    Guid AppointmentId,
    DateTime AppointmentStartsAt,
    string AppointmentType,
    string DoctorName,
    bool Mine,
    string Status,
    string? Subjective,
    string? Objective,
    string? Assessment,
    string? Plan,
    string? Cid10,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? FinalizedAt,
    IReadOnlyList<AddendumInfo> Addenda);

public sealed record AddendumInfo(Guid Id, Guid NoteId, string DoctorName, string Text, DateTime CreatedAt);

public sealed record PatientRecordExport(SummaryInfo? Summary, IReadOnlyList<NoteInfo> Notes);
