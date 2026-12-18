using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Api.Services;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Doctors;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Controllers;

/// <summary>
/// Médicos da clínica (Etapa 3, spec medicos-e-clinica). A equipe consulta; recepção e admin cadastram,
/// corrigem e convidam; só o admin desativa e reativa. Médico e admin precisam do 2FA ativo (ClinicalAccess).
/// </summary>
[ApiController]
[Route("api/doctors")]
[Authorize(Roles = StaffRoles, Policy = SecurityPolicies.ClinicalAccess)]
public class DoctorsController(
    IDoctorService doctors,
    UserManager<ApplicationUser> users,
    AccountEmails emails,
    IAuditLog audit,
    AppDbContext db) : ControllerBase
{
    private const string StaffRoles = Roles.Reception + "," + Roles.Admin + "," + Roles.Doctor;
    private const string EditorRoles = Roles.Reception + "," + Roles.Admin;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok((await doctors.ListAsync(ct)).Select(DoctorResponse.From));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var doctor = await doctors.GetAsync(id, ct);
        return doctor is null ? NotFound() : Ok(DoctorResponse.From(doctor));
    }

    [Authorize(Roles = EditorRoles)]
    [HttpPost]
    public async Task<IActionResult> Create(CreateDoctorRequest req, CancellationToken ct)
    {
        var result = await doctors.CreateAsync(new DoctorData(req.FullName, req.Crm, req.CrmState, req.Specialty), req.Email, ct);

        if (result.EmailError is not null)
        {
            return Conflict(new { error = result.EmailError, field = "email" });
        }

        if (result.Check != DoctorCheck.Ok)
        {
            return CheckError(result.Check);
        }

        if (req.SendInvite)
        {
            await SendInviteAsync(result.UserId!.Value, result.DoctorId!.Value, ct);
        }

        var created = await doctors.GetAsync(result.DoctorId!.Value, ct);
        return CreatedAtAction(nameof(Get), new { id = result.DoctorId }, DoctorResponse.From(created!));
    }

    [Authorize(Roles = EditorRoles)]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdateDoctorRequest req, CancellationToken ct)
    {
        var data = new DoctorData(req.FullName, req.Crm, req.CrmState, req.Specialty);
        return await doctors.UpdateAsync(id, data, req.Email, ct) switch
        {
            UpdateDoctorResult.Updated => Ok(DoctorResponse.From((await doctors.GetAsync(id, ct))!)),
            UpdateDoctorResult.NotFound => NotFound(),
            UpdateDoctorResult.EmailLocked => Conflict(new { error = "O médico já criou o acesso: o e-mail de entrada não é alterado por aqui.", field = "email" }),
            UpdateDoctorResult.EmailInUse => Conflict(new { error = "Este e-mail já tem uma conta no Telemed.", field = "email" }),
            UpdateDoctorResult.InvalidName => CheckError(DoctorCheck.InvalidName),
            UpdateDoctorResult.InvalidCrm => CheckError(DoctorCheck.InvalidCrm),
            UpdateDoctorResult.InvalidCrmState => CheckError(DoctorCheck.InvalidCrmState),
            UpdateDoctorResult.InvalidSpecialty => CheckError(DoctorCheck.InvalidSpecialty),
            _ => CheckError(DoctorCheck.DuplicateCrm)
        };
    }

    /// <summary>Reenvia o convite. O link anterior continua valendo até expirar ou até a senha ser criada.</summary>
    [Authorize(Roles = EditorRoles)]
    [HttpPost("{id:guid}/invite")]
    public async Task<IActionResult> ResendInvite(Guid id, CancellationToken ct)
    {
        var check = await doctors.CheckInviteAsync(id, ct);
        switch (check.State)
        {
            case DoctorInviteState.NotFound:
                return NotFound();
            case DoctorInviteState.Deactivated:
                return Conflict(new { error = "O acesso deste médico está desativado. Reative antes de convidar." });
            case DoctorInviteState.AlreadyActive:
                return Conflict(new { error = "O médico já criou o acesso. Se esqueceu a senha, ele usa \"Esqueci minha senha\"." });
        }

        await SendInviteAsync(check.UserId!.Value, id, ct);
        return Accepted(new { ok = true });
    }

    [Authorize(Roles = Roles.Admin)]
    [HttpPost("{id:guid}/deactivate")]
    public Task<IActionResult> Deactivate(Guid id, CancellationToken ct) => SetActiveAsync(id, false, ct);

    /// <summary>Quem ainda não tinha criado a senha precisa de um convite novo: o anterior deixou de valer.</summary>
    [Authorize(Roles = Roles.Admin)]
    [HttpPost("{id:guid}/reactivate")]
    public Task<IActionResult> Reactivate(Guid id, CancellationToken ct) => SetActiveAsync(id, true, ct);

    [Authorize(Roles = Roles.Admin)]
    [HttpPut("{id:guid}/prices")]
    public async Task<IActionResult> SetPrices(Guid id, DoctorPricesRequest req, CancellationToken ct) =>
        await doctors.SetPricesAsync(id, req.TelehealthCents, req.InPersonCents, ct) switch
        {
            SetPricesResult.Updated => Ok(DoctorResponse.From((await doctors.GetAsync(id, ct))!)),
            SetPricesResult.NotFound => NotFound(),
            _ => BadRequest(new { error = "Informe valores entre R$ 1,00 e R$ 100.000,00, ou deixe em branco para não cobrar." })
        };

    private async Task<IActionResult> SetActiveAsync(Guid id, bool active, CancellationToken ct) =>
        await doctors.SetActiveAsync(id, active, ct) switch
        {
            SetActiveResult.Done => Ok(DoctorResponse.From((await doctors.GetAsync(id, ct))!)),
            SetActiveResult.NotFound => NotFound(),
            SetActiveResult.OwnAccount => Conflict(new { error = "Você não pode desativar a sua própria conta." }),
            _ => Conflict(new { error = "Esta conta também administra a clínica e não é desativada por aqui." })
        };

    private async Task SendInviteAsync(Guid userId, Guid doctorId, CancellationToken ct)
    {
        var user = (await users.FindByIdAsync(userId.ToString()))!;
        var token = await users.GenerateUserTokenAsync(user, InviteTokenProvider.ProviderName, InviteTokenProvider.Purpose);
        await emails.SendDoctorInviteAsync(user, token, ct);
        audit.Record(AuditActions.InviteSent, nameof(Doctor), doctorId);
        await db.SaveChangesAsync(ct);
    }

    private ObjectResult CheckError(DoctorCheck check) => check switch
    {
        DoctorCheck.InvalidName => BadRequest(new { error = "Informe nome e sobrenome.", field = "fullName" }),
        DoctorCheck.InvalidCrm => BadRequest(new { error = "Informe o número do CRM, só com dígitos.", field = "crm" }),
        DoctorCheck.InvalidCrmState => BadRequest(new { error = "Escolha a UF do CRM.", field = "crmState" }),
        DoctorCheck.InvalidSpecialty => BadRequest(new { error = "Informe a especialidade.", field = "specialty" }),
        _ => Conflict(new { error = "Este CRM já está cadastrado na clínica.", field = "crm" })
    };
}
