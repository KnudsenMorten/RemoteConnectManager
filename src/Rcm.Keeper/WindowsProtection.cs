using System.Security.Cryptography;
using System.Text;

namespace Rcm.Keeper
{
    /// <summary>Ties the offline copy to the Windows user, on top of its own encryption.</summary>
    public static class WindowsProtection
    {
        private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("RCM offline copy v1");
        public static byte[] Protect(byte[] data) => ProtectedData.Protect(data, Purpose, DataProtectionScope.CurrentUser);
        public static byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Purpose, DataProtectionScope.CurrentUser);
    }
}
