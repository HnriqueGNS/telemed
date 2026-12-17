using System.ComponentModel.DataAnnotations;
using telemed.Application.ClinicalRecords;

namespace telemed.Api.Contracts;

public record SaveNoteRequest(
    [StringLength(10000)] string? Subjective,
    [StringLength(10000)] string? Objective,
    [StringLength(10000)] string? Assessment,
    [StringLength(10000)] string? Plan,
    [StringLength(10)] string? Cid10);

public record SaveSummaryRequest(
    [StringLength(10000)] string? Allergies,
    [StringLength(10000)] string? Medications,
    [StringLength(10000)] string? Problems,
    [StringLength(10000)] string? History);

public record AddAddendumRequest([Required, StringLength(10000)] string Text);

public record AddendumResponse(Guid Id, Guid NoteId, string DoctorName, string Text, DateTime CreatedAt)
{
    public static AddendumResponse From(AddendumInfo a) => new(a.Id, a.NoteId, a.DoctorName, a.Text, AgendaJson.Utc(a.CreatedAt));
}

public record NoteResponse(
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
    IReadOnlyList<AddendumResponse> Addenda)
{
    public static NoteResponse From(NoteInfo n) => new(n.Id, n.AppointmentId, AgendaJson.Utc(n.AppointmentStartsAt), n.AppointmentType, n.DoctorName, n.Mine,
        n.Status, n.Subjective, n.Objective, n.Assessment, n.Plan, n.Cid10, AgendaJson.Utc(n.CreatedAt), AgendaJson.Utc(n.UpdatedAt),
        n.FinalizedAt is { } f ? AgendaJson.Utc(f) : null, n.Addenda.Select(AddendumResponse.From).ToList());
}

public record SummaryResponse(string? Allergies, string? Medications, string? Problems, string? History, string DoctorName, DateTime UpdatedAt)
{
    public static SummaryResponse From(SummaryInfo s) => new(s.Allergies, s.Medications, s.Problems, s.History, s.DoctorName, AgendaJson.Utc(s.UpdatedAt));
}

public record RecordResponse(Guid PatientId, string PatientName, DateOnly BirthDate, SummaryResponse? Summary, IReadOnlyList<NoteResponse> Notes)
{
    public static RecordResponse From(RecordInfo r) =>
        new(r.PatientId, r.PatientName, r.BirthDate, r.Summary is null ? null : SummaryResponse.From(r.Summary), r.Notes.Select(NoteResponse.From).ToList());
}
