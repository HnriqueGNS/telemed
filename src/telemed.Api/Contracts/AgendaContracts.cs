using System.ComponentModel.DataAnnotations;
using System.Globalization;
using telemed.Application.Agenda;

namespace telemed.Api.Contracts;

/// <summary>Intervalo da grade: dia da semana (0 = domingo) e horas no formato HH:mm, no fuso de Brasília.</summary>
public record ScheduleRuleDto([Range(0, 6)] int DayOfWeek, [Required, StringLength(5)] string Start, [Required, StringLength(5)] string End)
{
    public static ScheduleRuleDto From(ScheduleRuleData r) => new((int)r.DayOfWeek, r.Start.ToString("HH:mm", CultureInfo.InvariantCulture), r.End.ToString("HH:mm", CultureInfo.InvariantCulture));

    public ScheduleRuleData? ToData() =>
        TimeOnly.TryParseExact(Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)
        && TimeOnly.TryParseExact(End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e)
            ? new ScheduleRuleData((DayOfWeek)DayOfWeek, s, e)
            : null;
}

public record ScheduleRequest(int SlotMinutes, bool OffersTelehealth, bool OffersInPerson, [Required, MaxLength(70)] ScheduleRuleDto[] Rules);

public record ScheduleResponse(Guid DoctorId, int SlotMinutes, bool OffersTelehealth, bool OffersInPerson, IReadOnlyList<ScheduleRuleDto> Rules)
{
    public static ScheduleResponse From(ScheduleInfo s) =>
        new(s.DoctorId, s.SlotMinutes, s.OffersTelehealth, s.OffersInPerson, s.Rules.Select(ScheduleRuleDto.From).ToList());
}

public record BlockRequest(DateOnly StartDate, DateOnly EndDate);

/// <summary>startsAt em ISO 8601 com fuso (ex.: 2026-12-20T13:00:00Z).</summary>
public record BookAppointmentRequest(Guid? PatientId, Guid DoctorId, DateTimeOffset StartsAt, [Required, StringLength(20)] string Type, [Required, StringLength(20)] string Reason);

public record RescheduleRequest(DateTimeOffset StartsAt);

public record CancelRequest([Required, StringLength(30)] string Reason);

public record OutcomeRequest([Required, StringLength(30)] string Status);

/// <summary>Consulta para a equipe.</summary>
public record AppointmentResponse(
    Guid Id,
    Guid PatientId,
    string PatientName,
    Guid DoctorId,
    string DoctorName,
    DateTime StartsAt,
    DateTime EndsAt,
    string Type,
    string Reason,
    string Status,
    string? CancelReason,
    Guid DoctorUserId,
    PaymentSummary? Payment)
{
    public static AppointmentResponse From(AppointmentInfo a) => new(a.Id, a.PatientId, a.PatientName, a.DoctorId, a.DoctorName,
        AgendaJson.Utc(a.StartsAt), AgendaJson.Utc(a.EndsAt), a.Type, a.Reason, a.Status, a.CancelReason, a.DoctorUserId, PaymentSummary.Of(a));
}

/// <summary>Resumo da cobrança da consulta (spec pagamentos); nulo quando a consulta não é cobrada.</summary>
public record PaymentSummary(string Status, int AmountCents)
{
    public static PaymentSummary? Of(AppointmentInfo a) =>
        a.PaymentStatus is { } s && a.PaymentAmountCents is { } v ? new(s, v) : null;
}

/// <summary>Consulta para o próprio paciente: sem dados de outros pacientes.</summary>
public record MyAppointmentResponse(
    Guid Id,
    Guid DoctorId,
    string DoctorName,
    string DoctorSpecialty,
    DateTime StartsAt,
    DateTime EndsAt,
    string Type,
    string Reason,
    string Status,
    string? CancelReason,
    PaymentSummary? Payment)
{
    public static MyAppointmentResponse From(AppointmentInfo a) => new(a.Id, a.DoctorId, a.DoctorName, a.DoctorSpecialty,
        AgendaJson.Utc(a.StartsAt), AgendaJson.Utc(a.EndsAt), a.Type, a.Reason, a.Status, a.CancelReason, PaymentSummary.Of(a));
}

public static class AgendaJson
{
    /// <summary>O SQLite dos testes devolve DateTime sem Kind: a resposta sai sempre em UTC (com Z).</summary>
    public static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
