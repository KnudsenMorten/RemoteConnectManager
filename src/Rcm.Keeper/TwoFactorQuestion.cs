using System;
using System.Collections.Generic;
using System.Linq;
using KeeperSecurity.Authentication;
using Rcm.Core;

namespace Rcm.Keeper
{
    public enum TwoFactorAction { UseCode, SendText, UseOtherMethod, SecurityKey }

    public sealed record TwoFactorOption(TwoFactorAction Action, TwoFactorChannel Channel, string Text);

    /// <summary>
    /// What to ask for as the second factor. An account can have several methods, and Keeper refuses a
    /// code that is sent as another method, so the question always says which code it wants.
    /// </summary>
    public sealed record TwoFactorQuestion(string Message, bool AskCode, IReadOnlyList<TwoFactorOption> Options)
    {
        /// <param name="chosen">The method the user has switched to, or null at first.</param>
        /// <param name="textSent">Keeper has been asked to send a text message.</param>
        public static TwoFactorQuestion Create(IReadOnlyList<TwoFactorChannel> codes, bool hasSecurityKey, TwoFactorChannel? chosen, bool textSent, string phone)
        {
            var options = new List<TwoFactorOption>();
            var message = "Confirm that it's you.";
            var askCode = false;
            if (codes.Count > 0)
            {
                // The authenticator app needs nothing sent, so it comes first.
                var current = chosen is { } c && codes.Contains(c) ? c : codes.Contains(TwoFactorChannel.Authenticator) ? TwoFactorChannel.Authenticator : codes[0];
                var text = current == TwoFactorChannel.TextMessage;
                var to = string.IsNullOrEmpty(phone) ? "" : " to " + phone;
                askCode = !text || textSent;
                message = !text ? $"Enter the code from {Name(current)}."
                    : textSent ? $"Enter the code from the text message{to}."
                    : $"Keeper can send you a code in a text message{to}.";
                if (askCode) options.Add(new(TwoFactorAction.UseCode, current, "Use the code"));
                if (codes.Contains(TwoFactorChannel.TextMessage))
                    options.Add(new(TwoFactorAction.SendText, TwoFactorChannel.TextMessage, text && textSent ? "Send a new text message" : "Send a text message" + to));
                options.AddRange(codes.Where(o => o != current && o != TwoFactorChannel.TextMessage).Select(o => new TwoFactorOption(TwoFactorAction.UseOtherMethod, o, "Use " + Name(o))));
            }
            if (hasSecurityKey) options.Add(new(TwoFactorAction.SecurityKey, TwoFactorChannel.SecurityKey, "Use my security key"));
            if (options.Count == 0) throw new RuleException("RCM supports a security key or a code as second factor. Set one up in Keeper.");
            return new(message, askCode, options);
        }

        /// <summary>
        /// With a passkey, Windows Hello is still asked for at every unlock, so one code in 30 days is enough. The code must also count for
        /// the new sign-in that the passkey starts. Without a passkey, Keeper asks for the code every time.
        /// </summary>
        /// <param name="longest">What the administrator allows in Keeper. When it says "every login", RCM asks for 30 days and Keeper decides.</param>
        public static TwoFactorDuration CodeCountsFor(bool hasPasskey, Authentication.TwoFactorExpiration? longest = null) => !hasPasskey ? TwoFactorDuration.EveryLogin : longest switch
        {
            // Keeper's library has no name for five minutes, and sends that for a value it doesn't know.
            Authentication.TwoFactorExpiration.TwoFaExp5Minutes => (TwoFactorDuration)(-1),
            Authentication.TwoFactorExpiration.TwoFaExp12Hours => TwoFactorDuration.Every12Hours,
            Authentication.TwoFactorExpiration.TwoFaExp24Hours => TwoFactorDuration.Every24Hours,
            _ => TwoFactorDuration.Every30Days,
        };

        internal static string Name(TwoFactorChannel channel) => channel switch
        {
            TwoFactorChannel.Authenticator => "your authenticator app",
            TwoFactorChannel.DuoSecurity => "Duo",
            TwoFactorChannel.RSASecurID => "RSA SecurID",
            TwoFactorChannel.KeeperDNA => "Keeper DNA",
            _ => "your second factor",
        };
    }
}