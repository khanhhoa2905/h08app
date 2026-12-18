using System.Security.Cryptography;
using System.Text;

namespace H08Multispectral;

public static class AuthService
{
    public static void EnsureDefaultAccounts(AppSettings settings)
    {
        settings.Accounts ??= new List<StoredUserAccount>();
        if (settings.Accounts.Count > 0)
        {
            return;
        }

        settings.Accounts.Add(CreateAccount("admin", "admin123", "Admin"));
        settings.Accounts.Add(CreateAccount("operator", "1234", "Operator"));
    }

    public static StoredUserAccount CreateAccount(string username, string password, string role)
    {
        var saltBytes = RandomNumberGenerator.GetBytes(16);
        var salt = Convert.ToBase64String(saltBytes);
        var hash = HashPassword(password, salt);
        return new StoredUserAccount
        {
            Username = username.Trim(),
            Salt = salt,
            PasswordHash = hash,
            Role = role
        };
    }

    public static StoredUserAccount? Authenticate(AppSettings settings, string username, string password)
    {
        EnsureDefaultAccounts(settings);
        var account = settings.Accounts.FirstOrDefault(a =>
            string.Equals(a.Username, username.Trim(), StringComparison.OrdinalIgnoreCase));
        if (account is null)
        {
            return null;
        }

        var candidateHash = HashPassword(password, account.Salt);
        return CryptographicOperations.FixedTimeEquals(
             Encoding.UTF8.GetBytes(candidateHash),
             Encoding.UTF8.GetBytes(account.PasswordHash))
            ? account
            : null;
    }

    private static string HashPassword(string password, string salt)
    {
        var input = Encoding.UTF8.GetBytes($"{salt}:{password}");
        var digest = SHA256.HashData(input);
        return Convert.ToHexString(digest);
    }
}
