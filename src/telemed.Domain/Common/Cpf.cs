namespace telemed.Domain.Common;

/// <summary>Regras do CPF: só dígitos, dígitos verificadores e a máscara mostrada à equipe.</summary>
public static class Cpf
{
    /// <summary>Tira pontos, traço e espaços. Não valida.</summary>
    public static string Normalize(string? value) => new((value ?? "").Where(char.IsAsciiDigit).ToArray());

    /// <summary>11 dígitos, não repetidos, com os dois dígitos verificadores corretos.</summary>
    public static bool IsValid(string digits)
    {
        if (digits.Length != 11 || !digits.All(char.IsAsciiDigit) || digits.All(c => c == digits[0]))
        {
            return false;
        }

        return CheckDigit(digits, 9) == digits[9] - '0' && CheckDigit(digits, 10) == digits[10] - '0';
    }

    /// <summary>"•••.456.789-••": a equipe vê o CPF inteiro só pelo "Mostrar", que fica na auditoria.</summary>
    public static string Mask(string digits) =>
        digits.Length == 11 ? $"•••.{digits[3..6]}.{digits[6..9]}-••" : "•••.•••.•••-••";

    private static int CheckDigit(string digits, int length)
    {
        var sum = 0;
        for (var i = 0; i < length; i++)
        {
            sum += (digits[i] - '0') * (length + 1 - i);
        }

        var rest = sum * 10 % 11;
        return rest == 10 ? 0 : rest;
    }
}
