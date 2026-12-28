---
title: "How your data is protected"
order: 600
version: "1.0.11"
verified: "2026-12-27"
---

## In Keeper

- Your vault is encrypted and decrypted on your PC. Keeper cannot read it.
- Every record has its own AES-256 key.
- Data is sent through TLS, with another layer of AES-256 inside.

Keeper describes this in its [encryption model](https://docs.keeper.io/en/enterprise-guide/keeper-encryption-model).

## When you sign in

- Keeper asks for your second factor when you unlock RCM. On a PC with a passkey, a code counts for up to 30 days, or less if your Keeper administrator has set a shorter time. Windows Hello or the master password is still needed at every unlock.
- A passkey with Windows Hello can replace the master password on a PC you have approved.
- RCM shows which steps you passed at this sign-in.

## In RCM

- RCM never shows or logs a password. It saves none on the PC unless you turn on **Work offline**.
- An account can only be used on servers in its own environment.
- RCM locks after 15 minutes without use, and when Windows locks. Sessions stay connected but hidden.
- When RCM locks, it signs out of the vault.
- RCM closes its memory to other ordinary programs. An administrator of the PC has more access, so use RCM on a PC you trust.
- The log on the PC holds the time, the name of the PC, the server's name and address, and the account name. It never holds a password or a code.

## If you turn on Work offline

Work offline is off until you turn it on. Then an encrypted copy of your servers, accounts and passwords is saved on the PC.

- **Encryption:** the copy is encrypted with AES-256. Its key is protected with RSA-3072, and only your Keeper master password opens that. Windows also ties the file to your user on that PC.
- **Second factor:** Keeper isn't asked for it. Somebody who has the PC, your Windows sign-in and your master password can use the copy.
- **Time limit:** RCM refuses a copy that is more than 7 days old, and removes the servers and passwords from it at the next start.
- **A person leaves, or loses access:** the copy still works until the next sync, for up to 7 days. RCM can't delete it from a distance. Change the passwords that the person had.
- **A PC is lost:** change your Keeper master password and the passwords in the copy. The time limit is a rule in RCM, so don't rely on it if somebody may know your master password.
- **Turn it off for a company:** in Keeper's Admin Console, open the role's enforcement policies, choose **Account Settings** and turn on **Restrict Offline Access**. Users with that role can't turn on Work offline, and RCM deletes a copy they already have at their next sign-in.

## Built with

| Module | What RCM uses it for |
|---|---|
| [Keeper's own .NET SDK](https://github.com/Keeper-Security/keeper-sdk-dotnet) | Sign-in, encryption and storage |
| [Microsoft Remote Desktop](https://learn.microsoft.com/windows/win32/termserv/remote-desktop-activex-control) | Remote Desktop, with the control that is part of Windows |
| [SSH.NET](https://github.com/sshnet/SSH.NET) | SSH, open source |
| [xterm.js](https://github.com/xtermjs/xterm.js) | The SSH screen, open source |
| [Microsoft WebView2](https://learn.microsoft.com/microsoft-edge/webview2/) | Shows the SSH screen |

RCM shows the same list, with the versions of the Keeper SDK and SSH.NET in use. Click **Connected to Keeper Security** at the bottom left.
