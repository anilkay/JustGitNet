using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace JustGitNet.Outside;

/// <summary>
/// Encrypts what the server must be able to read again, such as the token of another server. The key is in the data folder but not
/// in a backup, so a lost backup does not give these away; after a restore they must be entered again.
/// </summary>
public sealed class SecretBox(IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector = protection.CreateProtector("JustGitNet.Outside");

    public string Close(string secret) => _protector.Protect(secret);

    /// <summary>Null if it was closed with a key that is gone.</summary>
    public string? Open(string closed)
    {
        try
        {
            return _protector.Unprotect(closed);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
