using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.ClinicalRecords;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.ClinicalRecords;

public sealed partial class ClinicalRecordService(AppDbContext db, IAuditLog audit, ICurrentUser currentUser, TimeProvider clock) : IClinicalRecordService
{
    /// <summary>A evolução pode ser escrita desde que a sala da teleconsulta abre (15 min antes do início).</summary>
    public static readonly TimeSpan WritableBefore = TimeSpan.FromMinutes(15);

    /// <summary>Vínculo: consulta realizada ou ativa com o paciente (decisão 2).</summary>
    internal static readonly string[] LinkStatuses =
        [AppointmentStatuses.Completed, AppointmentStatuses.AwaitingConfirmation, AppointmentStatuses.Confirmed];

    /// <summary>Evolução só em consulta ativa ou realizada (não cancelada nem com falta).</summary>
    private static readonly string[] WritableStatuses = LinkStatuses;

    [GeneratedRegex(@"^[A-Z][0-9]{2}(\.[0-9A-Z]{1,2})?$")]
    private static partial Regex CidFormat();

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Médico da clínica atual ligado ao usuário logado.</summary>
    private Task<Doctor?> CurrentDoctorAsync(CancellationToken ct) =>
        currentUser.UserId is { } uid ? db.Doctors.FirstOrDefaultAsync(d => d.UserId == uid, ct) : Task.FromResult<Doctor?>(null);

    private Task<bool> HasLinkAsync(Guid doctorId, Guid patientId, CancellationToken ct) =>
        db.Appointments.AnyAsync(a => a.DoctorId == doctorId && a.PatientId == patientId && LinkStatuses.Contains(a.Status), ct);

    public async Task<RecordResult<RecordInfo>> GetRecordAsync(Guid patientId, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        if (doctor is null || !await HasLinkAsync(doctor.Id, patientId, ct)) return new(RecordError.NotFound);
        var patient = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == patientId, ct);
        if (patient is null) return new(RecordError.NotFound);

        var notes = await NotesAsync(patientId, doctor.Id, onlyFinal: false, ct);
        var summary = await SummaryAsync(patientId, ct);
        audit.Record(AuditActions.RecordViewed, nameof(Patient), patientId);
        await db.SaveChangesAsync(ct);
        return new(RecordError.None, new RecordInfo(patient.Id, patient.FullName, patient.BirthDate, summary, notes));
    }

    public async Task<RecordResult<SummaryInfo>> SaveSummaryAsync(Guid patientId, SummaryData data, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        if (doctor is null || !await HasLinkAsync(doctor.Id, patientId, ct)) return new(RecordError.NotFound);
        var version = new ClinicalSummary
        {
            PatientId = patientId,
            DoctorId = doctor.Id,
            Allergies = Clean(data.Allergies),
            Medications = Clean(data.Medications),
            Problems = Clean(data.Problems),
            History = Clean(data.History),
            CreatedAt = Now,
        };
        db.ClinicalSummaries.Add(version);
        audit.Record(AuditActions.RecordSummaryUpdated, nameof(Patient), patientId);
        await db.SaveChangesAsync(ct);
        return new(RecordError.None, new SummaryInfo(version.Allergies, version.Medications, version.Problems, version.History, doctor.FullName, version.CreatedAt));
    }

    public async Task<RecordResult<NoteInfo?>> GetNoteAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        var appointment = doctor is null ? null : await db.Appointments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appointmentId && a.DoctorId == doctor.Id, ct);
        if (appointment is null) return new(RecordError.NotFound);
        var note = await db.ClinicalNotes.AsNoTracking().FirstOrDefaultAsync(n => n.AppointmentId == appointmentId, ct);
        if (note is null) return new(RecordError.None, null);
        return new(RecordError.None, await ToInfoAsync(note, appointment, doctor!, ct));
    }

    public async Task<RecordResult<NoteInfo>> SaveNoteAsync(Guid appointmentId, NoteData data, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        var appointment = doctor is null ? null : await db.Appointments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appointmentId && a.DoctorId == doctor.Id, ct);
        if (appointment is null) return new(RecordError.NotFound);
        if (!WritableStatuses.Contains(appointment.Status) || Now < appointment.StartsAt - WritableBefore) return new(RecordError.NotWritable);
        var cid = Clean(data.Cid10)?.ToUpperInvariant();
        if (cid is not null && !CidFormat().IsMatch(cid)) return new(RecordError.InvalidCid);

        var note = await db.ClinicalNotes.FirstOrDefaultAsync(n => n.AppointmentId == appointmentId, ct);
        if (note is null)
        {
            note = new ClinicalNote { AppointmentId = appointmentId, PatientId = appointment.PatientId, DoctorId = doctor!.Id, CreatedAt = Now };
            db.ClinicalNotes.Add(note);
        }
        else if (note.Status == ClinicalNoteStatuses.Final)
        {
            return new(RecordError.Finalized);
        }

        note.Subjective = Clean(data.Subjective);
        note.Objective = Clean(data.Objective);
        note.Assessment = Clean(data.Assessment);
        note.Plan = Clean(data.Plan);
        note.Cid10 = cid;
        note.UpdatedAt = Now;
        audit.Record(AuditActions.RecordNoteSaved, nameof(ClinicalNote), note.Id);
        if (!await SaveAsync(ct)) return new(RecordError.Conflict);
        return new(RecordError.None, await ToInfoAsync(note, appointment, doctor!, ct));
    }

    public async Task<RecordResult<NoteInfo>> FinalizeNoteAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        var appointment = doctor is null ? null : await db.Appointments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appointmentId && a.DoctorId == doctor.Id, ct);
        if (appointment is null) return new(RecordError.NotFound);
        var note = await db.ClinicalNotes.FirstOrDefaultAsync(n => n.AppointmentId == appointmentId, ct);
        if (note is null) return new(RecordError.Empty);
        if (note.Status == ClinicalNoteStatuses.Final) return new(RecordError.Finalized);
        if (new[] { note.Subjective, note.Objective, note.Assessment, note.Plan }.All(string.IsNullOrWhiteSpace)) return new(RecordError.Empty);

        note.Status = ClinicalNoteStatuses.Final;
        note.FinalizedAt = Now;
        note.UpdatedAt = Now;
        audit.Record(AuditActions.RecordNoteFinalized, nameof(ClinicalNote), note.Id);
        if (!await SaveAsync(ct)) return new(RecordError.Conflict);
        return new(RecordError.None, await ToInfoAsync(note, appointment, doctor!, ct));
    }

    public async Task<RecordResult<AddendumInfo>> AddAddendumAsync(Guid noteId, string text, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        var note = doctor is null ? null : await db.ClinicalNotes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == noteId, ct);
        // Rascunho de outro médico também não existe para quem pergunta.
        if (note is null || (note.Status == ClinicalNoteStatuses.Draft && note.DoctorId != doctor!.Id) || !await HasLinkAsync(doctor!.Id, note.PatientId, ct))
            return new(RecordError.NotFound);
        if (note.Status != ClinicalNoteStatuses.Final) return new(RecordError.NotFinalized);
        var clean = Clean(text);
        if (clean is null) return new(RecordError.Empty);

        var addendum = new ClinicalAddendum { NoteId = note.Id, DoctorId = doctor.Id, Text = clean, CreatedAt = Now };
        db.ClinicalAddenda.Add(addendum);
        audit.Record(AuditActions.RecordAddendumAdded, nameof(ClinicalNote), note.Id);
        await db.SaveChangesAsync(ct);
        return new(RecordError.None, new AddendumInfo(addendum.Id, note.Id, doctor.FullName, addendum.Text, addendum.CreatedAt));
    }

    public async Task<PatientRecordExport> ExportAsync(Guid patientId, CancellationToken ct = default) =>
        new(await SummaryAsync(patientId, ct), await NotesAsync(patientId, null, onlyFinal: true, ct));

    private async Task<SummaryInfo?> SummaryAsync(Guid patientId, CancellationToken ct) =>
        await (from s in db.ClinicalSummaries.AsNoTracking()
               join d in db.Doctors on s.DoctorId equals d.Id
               where s.PatientId == patientId
               orderby s.CreatedAt descending
               select new SummaryInfo(s.Allergies, s.Medications, s.Problems, s.History, d.FullName, s.CreatedAt))
            .FirstOrDefaultAsync(ct);

    /// <summary>Evoluções do paciente, da mais recente para a mais antiga: finalizadas e os rascunhos do próprio médico.</summary>
    private async Task<IReadOnlyList<NoteInfo>> NotesAsync(Guid patientId, Guid? doctorId, bool onlyFinal, CancellationToken ct)
    {
        var rows = await (from n in db.ClinicalNotes.AsNoTracking()
                          join a in db.Appointments on n.AppointmentId equals a.Id
                          join d in db.Doctors on n.DoctorId equals d.Id
                          where n.PatientId == patientId
                                && (n.Status == ClinicalNoteStatuses.Final || (!onlyFinal && n.DoctorId == doctorId))
                          orderby a.StartsAt descending
                          select new { n, a.StartsAt, a.Type, d.FullName })
            .ToListAsync(ct);
        var ids = rows.Select(r => r.n.Id).ToList();
        var addenda = await (from x in db.ClinicalAddenda.AsNoTracking()
                             join d in db.Doctors on x.DoctorId equals d.Id
                             where ids.Contains(x.NoteId)
                             orderby x.CreatedAt
                             select new AddendumInfo(x.Id, x.NoteId, d.FullName, x.Text, x.CreatedAt))
            .ToListAsync(ct);
        return rows.Select(r => Info(r.n, r.StartsAt, r.Type, r.FullName, r.n.DoctorId == doctorId, addenda.Where(x => x.NoteId == r.n.Id).ToList())).ToList();
    }

    private async Task<NoteInfo> ToInfoAsync(ClinicalNote note, Appointment appointment, Doctor doctor, CancellationToken ct)
    {
        var addenda = await (from x in db.ClinicalAddenda.AsNoTracking()
                             join d in db.Doctors on x.DoctorId equals d.Id
                             where x.NoteId == note.Id
                             orderby x.CreatedAt
                             select new AddendumInfo(x.Id, x.NoteId, d.FullName, x.Text, x.CreatedAt))
            .ToListAsync(ct);
        return Info(note, appointment.StartsAt, appointment.Type, doctor.FullName, true, addenda);
    }

    private static NoteInfo Info(ClinicalNote n, DateTime startsAt, string type, string doctorName, bool mine, IReadOnlyList<AddendumInfo> addenda) =>
        new(n.Id, n.AppointmentId, startsAt, type, doctorName, mine, n.Status, n.Subjective, n.Objective, n.Assessment, n.Plan, n.Cid10,
            n.CreatedAt, n.UpdatedAt, n.FinalizedAt, addenda);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Duas abas finalizando ou criando a mesma evolução: só a primeira grava.</summary>
    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            return false;
        }
    }
}
