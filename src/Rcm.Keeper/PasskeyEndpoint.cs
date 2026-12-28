using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Authentication;
using Google.Protobuf;
using KeeperSecurity.Authentication;

namespace Rcm.Keeper
{
    /// <summary>
    /// Tells Keeper that a sign-in continues after a passkey. The pinned library leaves that out, and Keeper then asks for the
    /// master password but refuses it. Keeper fixed it in the library in December 2026, so this can go when the library is updated.
    /// </summary>
    public sealed class PasskeyEndpoint(IKeeperEndpoint inner) : IKeeperEndpoint, IDisposable
    {
        private bool _afterPasskey;

        /// <summary>The longest time Keeper lets a code count for this user, from the role in Keeper's Admin Console. Null until Keeper has said it.</summary>
        public TwoFactorExpiration? LongestCode { get; private set; }

        public async Task<byte[]> ExecuteRest(string endpoint, ApiRequestPayload payload)
        {
            if (endpoint == "authentication/start_login" && _afterPasskey)
            {
                _afterPasskey = false;
                var request = StartLoginRequest.Parser.ParseFrom(payload.Payload);
                request.LoginType = LoginType.PasskeyBio;
                payload.Payload = request.ToByteString();
            }
            var response = await inner.ExecuteRest(endpoint, payload);
            if (endpoint == "authentication/passkey/verify_authentication") _afterPasskey = true;
            if (endpoint == "authentication/start_login" && response is { Length: > 0 }) LongestCode = Longest(LoginResponse.Parser.ParseFrom(response)) ?? LongestCode;
            return response;
        }

        /// <summary>The strictest of the methods the user can choose from.</summary>
        public static TwoFactorExpiration? Longest(LoginResponse response) =>
            response.LoginState != LoginState.Requires2Fa || response.Channels.Count == 0 ? null : response.Channels.Min(c => c.MaxExpiration);

        public string ClientVersion { get => inner.ClientVersion; set => inner.ClientVersion = value; }
        public string DeviceName { get => inner.DeviceName; set => inner.DeviceName = value; }
        public string Locale { get => inner.Locale; set => inner.Locale = value; }
        public string Server { get => inner.Server; set => inner.Server = value; }
        public int ServerKeyId => inner.ServerKeyId;
        public IWebProxy WebProxy { get => inner.WebProxy; set => inner.WebProxy = value; }
        public bool IgnoreCertificateErrors => inner.IgnoreCertificateErrors;
        public string PushServer() => inner.PushServer();
        public byte[] EncryptWithKeeperKey(byte[] data, int keyId) => inner.EncryptWithKeeperKey(data, keyId);
        public void Dispose() => (inner as IDisposable)?.Dispose();
    }
}