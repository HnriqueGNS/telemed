namespace telemed.Domain.Common;

/// <summary>Regras do CNPJ numérico: só dígitos, dígitos verificadores e a formatação 00.000.000/0000-00.</summary>
public static class Cnpj
{
    private static readonly int[] FirstWeights = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
    private static readonly int[] SecondWeights = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];

    /// <summary>Tira pontos, barra, traço e espaços. Não valida.</summary>
    public static string Normalize(string? value) => new((value ?? "").Where(char.IsAsciiDigit).ToArray());

    /// <summary>14 dígitos, não repetidos, com os dois dígitos verificadores corretos.</summary>
    public static bool IsValid(string digits)
    {
        if (digits.Length != 14 || !digits.All(char.IsAsciiDigit) || digits.All(c => c == digits[0]))
        {
            return false;
        }

        return CheckDigit(digits, FirstWeights) == digits[12] - '0' && CheckDigit(digits, SecondWeights) == digits[13] - '0';
    }

    public static string Format(string digits) =>
        digits.Length == 14 ? $"{digits[..2]}.{digits[2..5]}.{digits[5..8]}/{digits[8..12]}-{digits[12..]}" : digits;

    private static int CheckDigit(string digits, int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            sum += (digits[i] - '0') * weights[i];
        }

        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }
}
