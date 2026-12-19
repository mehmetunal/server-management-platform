using System.Security.Cryptography;

namespace ServerManager.Application.DatabaseAccess;

/// <summary>
/// Kriptografik rastgele parola. Her karakter sınıfından en az biri bulunur (SQL Server parola politikası). Simge kümesi
/// kabuk, SQL ve bağlantı dizesi ayrıştırıcılarında özel anlamı olmayan karakterlerden seçilir (' " ` \ $ ; = ( ) yok).
/// </summary>
public static class DatabasePasswordGenerator
{
    public const int DefaultLength = 32;
    public const int MinLength = 16;

    private const string Lower = "abcdefghijkmnopqrstuvwxyz";
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Digits = "23456789";
    private const string Symbols = "!#%*+-?@^_~";
    private const string All = Lower + Upper + Digits + Symbols;

    public static string Generate(int length = DefaultLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, MinLength);

        var chars = new char[length];
        chars[0] = Pick(Lower);
        chars[1] = Pick(Upper);
        chars[2] = Pick(Digits);
        chars[3] = Pick(Symbols);
        for (var i = 4; i < length; i++)
            chars[i] = Pick(All);

        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    private static char Pick(string set) => set[RandomNumberGenerator.GetInt32(set.Length)];
}
