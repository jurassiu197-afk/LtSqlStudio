using System.Security.Cryptography;

namespace LtSqlStudio.Services;

/// <summary>
/// Slaptažodžių maiša: PBKDF2 su HMAC-SHA256, atsitiktine 16 baitų druska ir 600 000 iteracijų
/// (OWASP rekomendacija). Slaptažodžių niekada nesaugome atviru tekstu. Maišos formatas:
/// pbkdf2-sha256$iteracijos$druska$maiša (base64), todėl ateityje iteracijų skaičių galima didinti,
/// o senos maišos vis tiek bus tikrinamos pagal savo parametrus.
/// </summary>
public sealed class PasswordHasher
{
    private const string Scheme = "pbkdf2-sha256";
    private const int Iterations = 600_000;
    private const int SaltSize = 16;
    private const int KeySize = 32;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return $"{Scheme}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme)
            return false;

        // Ribos saugo nuo „sugadintos“ įrašo, dėl kurio patikra užstrigtų.
        if (!int.TryParse(parts[1], out var iterations) || iterations is < 1_000 or > 5_000_000)
            return false;

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            if (salt.Length < 8 || expected.Length < 16)
                return false;

            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
