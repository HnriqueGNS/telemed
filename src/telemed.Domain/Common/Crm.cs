namespace telemed.Domain.Common;

/// <summary>Registro no Conselho Regional de Medicina: número e UF do conselho.</summary>
public static class Crm
{
    /// <summary>As 27 UFs, cada uma com o seu CRM.</summary>
    public static readonly IReadOnlySet<string> States = new HashSet<string>(
    [
        "AC", "AL", "AM", "AP", "BA", "CE", "DF", "ES", "GO", "MA", "MG", "MS", "MT", "PA", "PB", "PE", "PI",
        "PR", "RJ", "RN", "RO", "RR", "RS", "SC", "SE", "SP", "TO"
    ]);

    /// <summary>Só dígitos, sem zeros à esquerda: "000123" e "123" são o mesmo registro.</summary>
    public static string Normalize(string? value)
    {
        var digits = new string((value ?? "").Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        return digits;
    }

    /// <summary>De 1 a 7 dígitos depois de normalizado (zero não é registro).</summary>
    public static bool IsValid(string normalized) => normalized.Length is >= 1 and <= 7 && normalized.All(char.IsAsciiDigit);

    public static string NormalizeState(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
