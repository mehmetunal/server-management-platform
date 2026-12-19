using System.Security.Cryptography;
using System.Text;

namespace ServerManager.Application.DatabaseAccess;

/// <summary>
/// PostgreSQL'in sakladığı SCRAM-SHA-256 doğrulayıcısını panelde üretir (RFC 5802 / 7677). Sunucuya düz parola yerine bu
/// değer gönderilir; böylece parola PostgreSQL loglarına (log_statement, pg_stat_statements) düşmez.
/// </summary>
public static class PostgresScram
{
    public const int Iterations = 4096;
    private const int SaltLength = 16;

    public static string CreateVerifier(string password) => CreateVerifier(password, RandomNumberGenerator.GetBytes(SaltLength), Iterations);

    internal static string CreateVerifier(string password, byte[] salt, int iterations)
    {
        // PostgreSQL SASLprep uygular; ürettiğimiz parolalar ASCII olduğundan normalizasyon değişiklik yapmaz.
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var storedKey = SHA256.HashData(clientKey);
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }
}
