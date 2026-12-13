using telemed.Domain.Common;

namespace telemed.Domain.Entities;

/// <summary>
/// Versão publicada dos Termos de Uso e da Política de Privacidade de uma clínica.
/// A versão vigente é a mais recente com EffectiveFrom já alcançado.
/// </summary>
public class TermsVersion : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }

    /// <summary>Número da versão, por exemplo "1.0".</summary>
    public string Version { get; set; } = default!;

    public string Content { get; set; } = default!;

    /// <summary>Resumo do que mudou em relação à versão anterior, um item por linha.</summary>
    public string? ChangesSummary { get; set; }

    public DateTime EffectiveFrom { get; set; } = DateTime.UtcNow;
    public DateTime PublishedAt { get; set; } = DateTime.UtcNow;
    public Guid? PublishedByUserId { get; set; }
}
