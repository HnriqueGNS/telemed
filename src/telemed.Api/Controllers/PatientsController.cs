using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Api.Services;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Patients;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Controllers;

/// <summary>
/// Cadastro de pacientes da clínica (Etapa 3). A equipe consulta; recepção e admin cadastram e corrigem.
/// Médico e admin precisam do 2FA ativo (ClinicalAccess).
/// </summary>
[ApiController]
[Route("api/patients")]
[Authorize(Roles = StaffRoles, Policy = SecurityPolicies.ClinicalAccess)]
public class PatientsController(
    IPatientService patients,
    UserManager<ApplicationUser> users,
    AccountEmails emails,
    IAuditLog audit,
    AppDbContext db) : ControllerBase
{
    private const string StaffRoles = Roles.Reception + "," + Roles.Admin + "," + Roles.Doctor;
    private const string EditorRoles = Roles.Reception + "," + Roles.Admin;

    /// <summary>Lista sem busca. pending=true: só quem está sem o consentimento vigente.</summary>
    [HttpGet]
    public Task<IActionResult> List([FromQuery] bool pending, CancellationToken ct) => PageAsync(null, pending, ct);

    /// <summary>
    /// Busca por parte do nome ou pelo CPF inteiro. POST com o texto no corpo: CPF e nome nunca vão na URL,
    /// que aparece no log de requisições.
    /// </summary>
    [HttpPost("search")]
    public Task<IActionResult> Search(SearchPatientsRequest req, CancellationToken ct) => PageAsync(req.Query, req.Pending, ct);

    private async Task<IActionResult> PageAsync(string? query, bool pending, CancellationToken ct)
    {
        var page = await patients.ListAsync(query, pending, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(new PatientPageResponse(page.Items.Select(PatientListItemResponse.From), page.Total, page.ConsentPending, page.CurrentTermsVersion));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var patient = await patients.GetAsync(id, ct);
        return patient is null ? NotFound() : Ok(PatientResponse.From(patient));
    }

    /// <summary>CPF completo ("Mostrar" na ficha). POST porque grava a visualização na auditoria; nunca em URL.</summary>
    [HttpPost("{id:guid}/cpf")]
    public async Task<IActionResult> RevealCpf(Guid id, CancellationToken ct)
    {
        var cpf = await patients.RevealCpfAsync(id, ct);
        if (cpf is null) return NotFound();

        Response.Headers.CacheControl = "no-store";
        return Ok(new { cpf });
    }

    [Authorize(Roles = EditorRoles)]
    [HttpPost]
    public async Task<IActionResult> Create(CreatePatientRequest req, CancellationToken ct)
    {
        var data = new PatientData(req.FullName, req.Cpf, req.BirthDate, req.Phone);
        var result = await patients.CreateAsync(data, req.Email, ct);

        if (result.EmailError is not null)
        {
            return Conflict(new { error = result.EmailError, field = "email" });
        }

        if (result.Check != PatientCheck.Ok)
        {
            return CheckError(result.Check);
        }

        if (req.SendInvite)
        {
            await SendInviteAsync(result.UserId!.Value, result.PatientId!.Value, ct);
        }

        var created = await patients.GetAsync(result.PatientId!.Value, ct);
        return CreatedAtAction(nameof(Get), new { id = result.PatientId }, PatientResponse.From(created!));
    }

    [Authorize(Roles = EditorRoles)]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdatePatientRequest req, CancellationToken ct)
    {
        var data = new PatientData(req.FullName, req.Cpf ?? "", req.BirthDate, req.Phone);
        return await patients.UpdateAsync(id, data, req.Email, ct) switch
        {
            UpdatePatientResult.Updated => Ok(PatientResponse.From((await patients.GetAsync(id, ct))!)),
            UpdatePatientResult.NotFound => NotFound(),
            UpdatePatientResult.AccountDeleted => Conflict(new { error = "A conta foi excluída a pedido do paciente: a ficha fica guardada só para consulta." }),
            UpdatePatientResult.EmailLocked => Conflict(new { error = "O paciente já criou o acesso: o e-mail de entrada não é alterado por aqui.", field = "email" }),
            UpdatePatientResult.EmailInUse => Conflict(new { error = "Este e-mail já tem uma conta no Telemed.", field = "email" }),
            UpdatePatientResult.InvalidName => CheckError(PatientCheck.InvalidName),
            UpdatePatientResult.InvalidCpf => CheckError(PatientCheck.InvalidCpf),
            UpdatePatientResult.InvalidBirthDate => CheckError(PatientCheck.InvalidBirthDate),
            UpdatePatientResult.InvalidPhone => CheckError(PatientCheck.InvalidPhone),
            _ => CheckError(PatientCheck.DuplicateCpf)
        };
    }

    /// <summary>Reenvia o convite. O link anterior continua valendo até expirar ou até a senha ser criada.</summary>
    [Authorize(Roles = EditorRoles)]
    [HttpPost("{id:guid}/invite")]
    public async Task<IActionResult> ResendInvite(Guid id, CancellationToken ct)
    {
        var check = await patients.CheckInviteAsync(id, ct);
        switch (check.State)
        {
            case InviteState.NotFound:
                return NotFound();
            case InviteState.AccountDeleted:
                return Conflict(new { error = "A conta foi excluída a pedido do paciente." });
            case InviteState.AlreadyActive:
                return Conflict(new { error = "O paciente já criou o acesso. Se esqueceu a senha, ele usa \"Esqueci minha senha\"." });
        }

        await SendInviteAsync(check.UserId!.Value, id, ct);
        return Accepted(new { ok = true });
    }

    private async Task SendInviteAsync(Guid userId, Guid patientId, CancellationToken ct)
    {
        var user = (await users.FindByIdAsync(userId.ToString()))!;
        var token = await users.GenerateUserTokenAsync(user, InviteTokenProvider.ProviderName, InviteTokenProvider.Purpose);
        await emails.SendPatientInviteAsync(user, token, ct);
        audit.Record(AuditActions.InviteSent, nameof(Patient), patientId);
        await db.SaveChangesAsync(ct);
    }

    private ObjectResult CheckError(PatientCheck check) => check switch
    {
        PatientCheck.InvalidName => BadRequest(new { error = "Informe nome e sobrenome.", field = "fullName" }),
        PatientCheck.InvalidCpf => BadRequest(new { error = "CPF inválido.", field = "cpf" }),
        PatientCheck.InvalidBirthDate => BadRequest(new { error = "Informe uma data de nascimento válida.", field = "birthDate" }),
        PatientCheck.InvalidPhone => BadRequest(new { error = "Telefone incompleto.", field = "phone" }),
        _ => Conflict(new { error = "Já existe um paciente com este CPF.", field = "cpf" })
    };
}

/// <summary>A ficha do próprio paciente (Etapa 3: "o paciente vê só os próprios dados").</summary>
[ApiController]
[Route("api/patients/me")]
[Authorize(Roles = Roles.Patient)]
public class MyPatientController(IPatientService patients, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();
        var patient = await patients.GetByUserAsync(userId, ct);
        return patient is null ? NotFound() : Ok(PatientResponse.From(patient));
    }
}
