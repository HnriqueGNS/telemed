namespace telemed.Domain.Entities;

public class Clinic
{
    public Guid Id { get; set; }
    public string Name { get; set; } = default!;
    /// <summary>Só dígitos.</summary>
    public string? Cnpj { get; set; }

    /// <summary>Endereço de atendimento presencial, em uma linha.</summary>
    public string? Address { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}