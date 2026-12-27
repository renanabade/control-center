using System.Globalization;
using System.Text;

namespace WinControl.Services;

public static class Busca
{
    /// <summary>Todas as palavras digitadas aparecem no texto, sem ligar para acento nem maiúscula ("musica volume" acha "Volume da música").</summary>
    public static bool Combina(string texto, string? procurado)
    {
        if (string.IsNullOrWhiteSpace(procurado)) return true;
        string t = Simples(texto);
        return Simples(procurado).Split(' ', StringSplitOptions.RemoveEmptyEntries).All(t.Contains);
    }

    private static string Simples(string s) => string.Concat(s.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
}
