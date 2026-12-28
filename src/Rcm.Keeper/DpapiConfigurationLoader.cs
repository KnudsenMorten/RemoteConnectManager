using System.IO;
using System.Security.Cryptography;
using System.Text;
using KeeperSecurity.Configuration;

namespace Rcm.Keeper
{
    /// <summary>
    /// Stores Keeper's device settings encrypted for the current Windows user.
    /// The SDK's own file loader writes the device's private key as readable text.
    /// </summary>
    public sealed class DpapiConfigurationLoader : IJsonConfigurationLoader
    {
        private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("RCM Keeper device settings v1");
        private readonly string _path;

        public DpapiConfigurationLoader(string path) => _path = path;

        public byte[] LoadJson()
        {
            if (!File.Exists(_path)) return Encoding.UTF8.GetBytes("{}");
            return ProtectedData.Unprotect(File.ReadAllBytes(_path), Purpose, DataProtectionScope.CurrentUser);
        }

        public void StoreJson(byte[] json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temporary = _path + ".new";
            File.WriteAllBytes(temporary, ProtectedData.Protect(json, Purpose, DataProtectionScope.CurrentUser));
            File.Move(temporary, _path, true);
        }
    }
}
