using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KeeperBiometrics;
using KeeperSecurity.Authentication;
using KeeperSecurity.Authentication.Sync;
using KeeperSecurity.Configuration;
using KeeperSecurity.Utils;
using Rcm.Core;

namespace Rcm.Keeper
{
    using PublicKeyCredentialRequestOptions = KeeperSecurity.Authentication.PublicKeyCredentialRequestOptions;

    /// <summary>One question to the user. Button is the index in Buttons.</summary>
    public sealed record Prompt(string Title, string Message, bool AskText, bool IsPassword, params string[] Buttons);

    public sealed record PromptAnswer(int Button, string Text);

    public interface ISignInPrompts
    {
        /// <summary>Returns null when the user cancels.</summary>
        Task<PromptAnswer> AskAsync(Prompt prompt, CancellationToken cancellation);
        void ShowProgress(string text);

        /// <summary>For finding out why a sign-in fails. Never a code or password.</summary>
        void Log(string what, string detail);
    }

    /// <summary>One of Keeper's data centres. An account exists in only one of them.</summary>
    public sealed record KeeperRegion(string Name, string Server);

    /// <summary>Signs in to Keeper: the second factor, then the passkey, or the master password when that fails.</summary>
    public static class KeeperSignIn
    {
        public static IReadOnlyList<KeeperRegion> Regions { get; } =
        [
            new("Europe", "keepersecurity.eu"), new("United States", "keepersecurity.com"), new("Australia", "keepersecurity.com.au"),
            new("Canada", "keepersecurity.ca"), new("Japan", "keepersecurity.jp"),
        ];

        /// <summary>The region this PC used last. Only a known one, so a changed settings file can't send the sign-in elsewhere.</summary>
        public static KeeperRegion LastRegion(string settingsPath)
        {
            var server = new JsonConfigurationStorage(new DpapiConfigurationLoader(settingsPath)).Get().LastServer;
            return Regions.FirstOrDefault(r => r.Server.Equals(server, StringComparison.OrdinalIgnoreCase)) ?? Regions[0];
        }

        /// <summary>What the company chose when it installed RCM on many PCs. Also here only a known region counts.</summary>
        public static KeeperRegion PresetRegion(string settingsPath)
        {
            var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(settingsPath), "region.txt");
            try { return System.IO.File.Exists(file) ? Regions.FirstOrDefault(r => r.Server.Equals(System.IO.File.ReadAllText(file).Trim(), StringComparison.OrdinalIgnoreCase)) : null; }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return null; }
        }

        public static string LastEmail(string settingsPath) =>
            new JsonConfigurationStorage(new DpapiConfigurationLoader(settingsPath)).Get().LastLogin ?? "";

        /// <summary>Keeper's library saves the email only after a completed sign-in. A wrong code must not mean typing it again.</summary>
        public static void RememberEmail(IConfigurationStorage storage, string email)
        {
            var settings = storage.Get();
            settings.LastLogin = email;
            storage.Put(settings);
        }

        public static async Task<IVaultStore> SignInAsync(string email, KeeperRegion region, string settingsPath, ISignInPrompts prompts, Func<IntPtr> window, IKeeperEndpoint server = null)
        {
            var storage = new JsonConfigurationStorage(new DpapiConfigurationLoader(settingsPath));
            var settings = storage.Get();
            settings.LastServer = region.Server;
            storage.Put(settings);

            var passkey = new BiometricLoginProviderAdapter();
            var callback = new Callback(window);
            var endpoint = new PasskeyEndpoint(server ?? new KeeperEndpoint(storage));
            callback.LongestCode = () => endpoint.LongestCode;
            var auth = new AuthSync(storage, endpoint) { BiometricLoginProvider = passkey, ResumeSession = false, UiCallback = callback };
            try
            {
                prompts.ShowProgress("Contacting Keeper…");
                await auth.Login(email);
                if (auth.Step is not ErrorStep) RememberEmail(storage, email);
                var usedPasskey = await RunStepsAsync(auth, email, callback, prompts);

                if (auth.Step is ErrorStep error) throw new RuleException("Keeper refused the sign-in: " + error.Message);
                if (!auth.IsAuthenticated()) throw new RuleException("The sign-in wasn't completed.");

                // A stolen Windows session must never be enough to open the vault.
                if (auth.AuthContext.Settings?.PersistentLogin == true) await auth.SetSessionParameter("persistent_login", "0");
                if (!usedPasskey)
                {
                    await OfferPasskeyAsync(auth, email, passkey, prompts);
                    if (passkey.HasCredential(email)) await AllowPasskeyAsync(auth, prompts);
                }

                prompts.ShowProgress("Opening the vault…");
                return new KeeperVaultStore(auth, email, callback.Passed.Distinct().ToArray());
            }
            catch
            {
                if (auth.IsAuthenticated()) { try { await auth.Logout(); } catch (Exception) { /* The first error matters more. */ } }
                auth.Dispose();
                throw;
            }
        }

        private static async Task<bool> RunStepsAsync(AuthSync auth, string email, Callback callback, ISignInPrompts prompts)
        {
            var note = "";
            // The passkey replaces the master password, so it is used where Keeper asks for that. It starts a new sign-in at Keeper,
            // and Keeper refuses to continue one that needs a second factor after the passkey ("Invalid Login State").
            callback.HasPasskey = auth.BiometricLoginProvider.IsAvailable() && auth.BiometricLoginProvider.HasCredential(email);
            var passkeyTried = false;
            while (!auth.IsCompleted)
            {
                prompts.Log("sign-in step", auth.Step.State.ToString());
                if (callback.HasPasskey && !passkeyTried && auth.Step is PasswordStep)
                {
                    passkeyTried = true;
                    prompts.ShowProgress("Confirm with Windows Hello…");
                    var result = await auth.TryBiometricLoginAsync();
                    prompts.Log("sign-in with passkey", $"accepted: {result.Success}, now: {auth.Step.State} {result.ErrorMessage}");
                    if (auth.IsAuthenticated()) { callback.Passed.Add("Windows Hello passkey"); return true; }
                    note = result.Success ? "Keeper accepted Windows Hello, but also needs your master password this time.\n\n" : "Windows Hello didn't work: " + result.ErrorMessage + "\n\n";
                    if (result.Success)
                    {
                        // A sign-in that started with the passkey refuses the master password, so start over without the passkey.
                        prompts.ShowProgress("Contacting Keeper…");
                        await auth.Login(email);
                    }
                    continue;
                }

                // Keeper can move on by itself, for example when another device approves this PC.
                using var moved = new CancellationTokenSource();
                callback.StepChanged = () => { try { moved.Cancel(); } catch (ObjectDisposedException) { } };
                var approving = auth.Step is DeviceApprovalStep;
                try
                {
                    if (!await HandleStepAsync(auth, callback, note, prompts, moved.Token)) { auth.Cancel(); return false; }
                    note = "";
                }
                catch (OperationCanceledException) when (moved.IsCancellationRequested) { note = ""; }
                catch (KeeperAuthFailed e) { note = Refused(auth, "auth_failed", e.Message, prompts); }
                catch (KeeperApiException e) { note = Refused(auth, e.Code, e.Message, prompts); }
                catch (KeeperCanceled e) { prompts.Log("sign-in stopped by Keeper", $"{e.Reason}: {e.Message}"); throw; }
                finally
                {
                    callback.StepChanged = null;
                    if (approving && auth.Step is not (null or DeviceApprovalStep or ErrorStep)) callback.Passed.Add("This PC was approved");
                }
            }
            return false;
        }

        /// <summary>Shows Keeper's own reason, because "wrong code" and "too many attempts" need different actions.</summary>
        private static string Refused(AuthSync auth, string code, string message, ISignInPrompts prompts)
        {
            prompts.Log("sign-in step refused", $"{auth.Step?.State}, {code}: {message}");
            return $"That wasn't accepted. Keeper says: {(string.IsNullOrWhiteSpace(message) ? code : message)}\n\n";
        }

        /// <summary>Returns false when the user cancels.</summary>
        private static async Task<bool> HandleStepAsync(AuthSync auth, Callback callback, string note, ISignInPrompts prompts, CancellationToken moved)
        {
            PromptAnswer answer;
            switch (auth.Step)
            {
                case DeviceApprovalStep step:
                    // Only by email. Keeper's other ways need its answer in the middle of the sign-in, and RCM doesn't listen for that.
                    answer = await prompts.AskAsync(callback.EmailSent
                        ? new Prompt("Approve this PC", note + "Keeper has sent you an email. Enter the code from it, or press the link in it and leave the code empty.", true, false, "Continue", "Send a new email")
                        : new Prompt("Approve this PC", note + "Keeper doesn't know this PC yet, and can send you an email to approve it.", false, false, "Send me an email"), moved);
                    if (answer == null) return false;
                    var emailCode = answer.Text.Replace(" ", "");
                    prompts.Log("approve this PC", $"email sent: {callback.EmailSent}, button {answer.Button}, {emailCode.Count(char.IsDigit)} digits");
                    if (!callback.EmailSent || answer.Button == 1)
                    {
                        prompts.ShowProgress("Asking Keeper for an email…");
                        await step.SendPush(DeviceApprovalChannel.Email);
                        callback.EmailSent = true;
                        return true;
                    }
                    prompts.ShowProgress("Checking…");
                    if (emailCode.Length > 0) await step.SendCode(DeviceApprovalChannel.Email, emailCode);
                    else await step.Resume();
                    return true;

                case TwoFactorStep step:
                    step.Duration = TwoFactorQuestion.CodeCountsFor(callback.HasPasskey, callback.LongestCode());
                    var question = TwoFactorQuestion.Create(step.Channels.Where(step.IsCodeChannel).ToArray(), step.Channels.Contains(TwoFactorChannel.SecurityKey),
                        callback.Method, callback.TextSent, step.GetPhoneNumber(TwoFactorChannel.TextMessage));
                    answer = await prompts.AskAsync(new Prompt("Second factor", note + question.Message, question.AskCode, false, question.Options.Select(o => o.Text).ToArray()), moved);
                    if (answer == null) return false;
                    var option = question.Options[answer.Button];
                    prompts.Log("second factor", $"{option.Action} {option.Channel}, offered: {string.Join(" ", step.Channels)}, {answer.Text.Count(char.IsDigit)} digits, counts for: {step.Duration}, Keeper allows: {callback.LongestCode()}");
                    switch (option.Action)
                    {
                        case TwoFactorAction.UseCode:
                            // Authenticator apps show the code with a space in the middle.
                            await step.SendCode(option.Channel, answer.Text.Replace(" ", ""));
                            callback.Passed.Add("Code from " + (option.Channel == TwoFactorChannel.TextMessage ? "a text message" : TwoFactorQuestion.Name(option.Channel)));
                            break;
                        case TwoFactorAction.SendText:
                            prompts.ShowProgress("Asking Keeper for a text message…");
                            await step.SendPush(TwoFactorPushAction.TextMessage);
                            (callback.Method, callback.TextSent) = (option.Channel, true);
                            break;
                        case TwoFactorAction.UseOtherMethod:
                            callback.Method = option.Channel;
                            break;
                        default:
                            prompts.ShowProgress("Touch your security key…");
                            await step.SendPush(TwoFactorPushAction.SecurityKey);
                            callback.Passed.Add("Security key");
                            break;
                    }
                    return true;

                case PasswordStep step:
                    answer = await prompts.AskAsync(new Prompt("Master password",
                        note + "Enter your Keeper master password.", true, true, "Continue"), moved);
                    if (answer == null) return false;
                    prompts.ShowProgress("Checking…");
                    await step.VerifyPassword(answer.Text);
                    callback.Passed.Add("Master password");
                    return true;

                default:
                    throw new RuleException("Keeper asked for a sign-in step that RCM doesn't support. Sign in to the Keeper web vault once, then try again.");
            }
        }

        /// <summary>
        /// Keeper asks for the master password after a passkey until this PC may unlock the vault without it. Keeper keeps the vault's
        /// key encrypted for this PC, and hands it out only after a complete sign-in.
        /// </summary>
        private static async Task AllowPasskeyAsync(AuthSync auth, ISignInPrompts prompts)
        {
            try
            {
                var device = (await auth.LoadAccountSummary()).Devices.FirstOrDefault(d => d.EncryptedDeviceToken.ToByteArray().SequenceEqual(auth.DeviceToken));
                if (device == null) { prompts.Log("sign-in with passkey", "this PC isn't in Keeper's list"); return; }
                if (!device.EncryptedDataKeyPresent) await auth.RegisterDataKeyForDevice(device);
                prompts.Log("sign-in with passkey", device.EncryptedDataKeyPresent ? "this PC was already registered" : "this PC is now registered");
            }
            // The user is signed in, so this can wait until next time.
            catch (Exception e) { prompts.Log("sign-in with passkey", $"registering this PC failed: {e.GetType().Name}: {e.Message}"); }
        }

        private static async Task OfferPasskeyAsync(AuthSync auth, string email, BiometricLoginProviderAdapter passkey, ISignInPrompts prompts)
        {
            if (!passkey.IsAvailable() || passkey.HasCredential(email)) return;
            var answer = await prompts.AskAsync(new Prompt("Use a passkey next time?",
                "Register Windows Hello on this PC, so you don't need the master password again.", false, false, "Register passkey", "Not now"), CancellationToken.None);
            if (answer?.Button != 0) return;
            prompts.ShowProgress("Confirm with Windows Hello…");
            var result = await PasskeyManager.RegisterPasskeyAsync(auth, "RCM on " + Environment.MachineName);
            if (!result.Success)
                await prompts.AskAsync(new Prompt("The passkey wasn't registered", result.ErrorMessage, false, false, "Continue"), CancellationToken.None);
        }

        private sealed class Callback : IAuthSyncCallback, IAuthSecurityKeyUI
        {
            private readonly Func<IntPtr> _window;
            public Callback(Func<IntPtr> window) => _window = window;
            public Action StepChanged { get; set; }

            /// <summary>The second factor the user has switched to, and whether a text message was asked for.</summary>
            public TwoFactorChannel? Method { get; set; }

            /// <summary>Keeper has sent the email that approves this PC.</summary>
            public bool EmailSent { get; set; }
            public bool TextSent { get; set; }
            public bool HasPasskey { get; set; }
            public Func<Authentication.TwoFactorExpiration?> LongestCode { get; set; }

            /// <summary>What Keeper has accepted. Each is added only after Keeper said yes.</summary>
            public List<string> Passed { get; } = [];
            public void OnNextStep() => StepChanged?.Invoke();

            public async Task<string> AuthenticatePublicKeyRequest(PublicKeyCredentialRequestOptions request)
            {
                var signed = await WinWebAuthn.Authenticate.GetAssertion(_window(), request, CancellationToken.None);
                var id = signed.credentialId.Base64UrlEncode();
                return Encoding.UTF8.GetString(JsonUtils.DumpJson(new KeeperWebAuthnSignature
                {
                    id = id,
                    rawId = id,
                    response = new SignatureResponse
                    {
                        authenticatorData = signed.authenticatorData.Base64UrlEncode(),
                        clientDataJSON = signed.clientData.Base64UrlEncode(),
                        signature = signed.signatureData.Base64UrlEncode(),
                    },
                    type = "public-key",
                    clientExtensionResults = new ClientExtensionResults(),
                }, false));
            }
        }
    }
}
