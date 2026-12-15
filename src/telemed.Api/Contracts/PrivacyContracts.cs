using System.ComponentModel.DataAnnotations;
using telemed.Application.Privacy;
using telemed.Domain.Entities;

namespace telemed.Api.Contracts;

public record CreateDataRequest(
    [Required, RegularExpression("^(copy|deletion)$", ErrorMessage = "Use copy ou deletion.")] string Type);

public record RefuseDataRequest(
    [Required, StringLength(500, MinimumLength = 10, ErrorMessage = "Explique o motivo em 10 a 500 caracteres.")] string Reason);

public record DataRequestResponse(
    Guid Id,
    string Type,
    string Status,
    DateTime RequestedAt,
    DateTime DueAt,
    DateTime? ResolvedAt,
    string? RefusalReason,
    DateTime? ExportAvailableUntil,
    bool ExportAvailable)
{
    public static DataRequestResponse From(DataSubjectRequestInfo r) => new(
        r.Id, r.Type, r.Status, r.RequestedAt, r.DueAt, r.ResolvedAt, r.RefusalReason, r.ExportAvailableUntil,
        r.ExportAvailableUntil is { } ate && ate >= DateTime.UtcNow);
}

public record AdminDataRequestResponse(
    Guid Id,
    string Type,
    string Status,
    DateTime RequestedAt,
    DateTime DueAt,
    bool Overdue,
    DateTime? ResolvedAt,
    Guid PatientUserId,
    string PatientName,
    string? PatientEmail)
{
    public static AdminDataRequestResponse From(DataSubjectRequestAdminInfo r) => new(
        r.Id, r.Type, r.Status, r.RequestedAt, r.DueAt,
        r.Status == DataSubjectRequestStatuses.Open && r.DueAt < DateTime.UtcNow,
        r.ResolvedAt, r.PatientUserId, r.PatientName, r.PatientEmail);
}
