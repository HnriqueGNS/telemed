using System.ComponentModel.DataAnnotations;
using telemed.Application.Documents;

namespace telemed.Api.Contracts;

public record PrescriptionItemRequest([StringLength(200)] string? Medication, [StringLength(500)] string? Dosage, [StringLength(100)] string? Quantity);

public record PrescriptionRequest([MaxLength(50)] List<PrescriptionItemRequest>? Items, [StringLength(2000)] string? Notes);

public record CertificateRequest(
    [StringLength(20)] string? Kind,
    int? Days,
    DateOnly? StartDate,
    [StringLength(10)] string? Cid10,
    bool CidAuthorized,
    [StringLength(2000)] string? Notes);

public record ExamRequestRequest([MaxLength(50)] List<string>? Exams, [StringLength(2000)] string? ClinicalIndication);

public record CreateDocumentRequest(
    [Required, StringLength(20)] string Type,
    PrescriptionRequest? Prescription,
    CertificateRequest? Certificate,
    ExamRequestRequest? ExamRequest)
{
    public DocumentData ToData() => new(
        Type,
        Prescription is null ? null : new PrescriptionData((Prescription.Items ?? []).Select(i => new PrescriptionItem(i.Medication ?? "", i.Dosage ?? "", i.Quantity ?? "")).ToList(), Prescription.Notes),
        Certificate is null ? null : new CertificateData(Certificate.Kind ?? "", Certificate.Days, Certificate.StartDate, Certificate.Cid10, Certificate.CidAuthorized, Certificate.Notes),
        ExamRequest is null ? null : new ExamRequestData((ExamRequest.Exams ?? []).ToList(), ExamRequest.ClinicalIndication));
}

public record CancelDocumentRequest([Required, StringLength(500)] string Reason);

public record SignatureStartResponse(Guid DocumentId, string AuthorizeUrl)
{
    public static SignatureStartResponse From(SignatureStart s) => new(s.DocumentId, s.AuthorizeUrl);
}

public record DocumentResponse(
    Guid Id,
    Guid AppointmentId,
    DateTime AppointmentStartsAt,
    string Type,
    string Status,
    string DoctorName,
    bool Mine,
    DateTime CreatedAt,
    DateTime? SignedAt,
    DateTime? CancelledAt,
    string? CancelReason,
    string? VerificationCode,
    string? PdfSha256,
    bool TestSignature,
    DocumentData Content)
{
    public static DocumentResponse From(DocumentInfo d) => new(
        d.Id, d.AppointmentId, AgendaJson.Utc(d.AppointmentStartsAt), d.Type, d.Status, d.DoctorName, d.Mine, AgendaJson.Utc(d.CreatedAt),
        Utc(d.SignedAt), Utc(d.CancelledAt), d.CancelReason, d.VerificationCode, d.PdfSha256, d.TestSignature, d.Content);

    internal static DateTime? Utc(DateTime? value) => value is { } v ? AgendaJson.Utc(v) : null;
}

public record MyDocumentResponse(Guid Id, string Type, string Status, string DoctorName, DateTime AppointmentStartsAt, DateTime? SignedAt, DateTime? CancelledAt)
{
    public static MyDocumentResponse From(MyDocumentInfo d) => new(
        d.Id, d.Type, d.Status, d.DoctorName, AgendaJson.Utc(d.AppointmentStartsAt), DocumentResponse.Utc(d.SignedAt), DocumentResponse.Utc(d.CancelledAt));
}

public record PublicDocumentResponse(
    string Type,
    string Status,
    DateTime SignedAt,
    DateTime? CancelledAt,
    string DoctorName,
    string Crm,
    string CrmState,
    string ClinicName,
    string PdfSha256,
    bool TestSignature)
{
    public static PublicDocumentResponse From(PublicDocumentInfo d) => new(
        d.Type, d.Status, AgendaJson.Utc(d.SignedAt), DocumentResponse.Utc(d.CancelledAt), d.DoctorName, d.Crm, d.CrmState, d.ClinicName, d.PdfSha256, d.TestSignature);
}
