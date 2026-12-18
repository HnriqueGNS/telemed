using telemed.Domain.Common;

namespace telemed.Domain.Entities;

public class Doctor : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid UserId { get; set; }
    public string FullName { get; set; } = default!;
    public string Crm { get; set; } = default!;
    public string CrmState { get; set; } = default!;
    public string Specialty { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Duração de cada consulta, em minutos (15, 20, 30, 45 ou 60).</summary>
    public int SlotMinutes { get; set; } = 30;
    public bool OffersTelehealth { get; set; } = true;
    public bool OffersInPerson { get; set; } = true;

    /// <summary>Valor da teleconsulta, em centavos. Sem valor, a teleconsulta não é cobrada (spec pagamentos).</summary>
    public int? TelehealthPriceCents { get; set; }

    /// <summary>Valor da consulta presencial, em centavos.</summary>
    public int? InPersonPriceCents { get; set; }

    public const int MinPriceCents = 100;
    public const int MaxPriceCents = 10_000_000;

    public int? PriceFor(string appointmentType) =>
        appointmentType == AppointmentTypes.Telehealth ? TelehealthPriceCents : InPersonPriceCents;

    public static readonly int[] AllowedSlotMinutes = [15, 20, 30, 45, 60];
}