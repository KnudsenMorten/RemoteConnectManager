# Remote Connect Manager (RCM) - Community edition

A Windows app for Remote Desktop and SSH that keeps everything in your own Keeper vault. There is no database, and no server of ours in between.

RCM is made by [Invardia](https://invardia.com) (2linkIT ApS). The Community edition is free, for one person.

## What it does

- Shows all your environments, servers and accounts in one list, with search.
- Opens Remote Desktop and SSH sessions in tabs.
- Uses the right account for each server, without showing you the password.
- Splits an environment in Tier 0 and Tier 1, if you want that.
- Locks after 15 minutes without use, and when Windows locks. Your sessions stay connected.
- Imports servers from a CSV file, and servers and accounts from Rocket Remote Desktop (`.rde`).

**Not tried yet:** we have tested the import from CSV with invented data, but not with a real Keeper vault. Signing in to a server with a Microsoft work account (Entra ID), with an SSH key, or with Restricted Admin is in the program, but not tried on a real server.

## What you need

- Windows 11 on a PC you trust
- A [Keeper](https://www.keepersecurity.com) account with a second factor. Keeper Business (password manager) is required, with at least 5 users. The subscription is separate and not included. You buy it from Keeper Security.
- [Git](https://git-scm.com): `winget install Git.Git`

## Install

```powershell
git clone --recurse-submodules https://github.com/KnudsenMorten/RemoteConnectManager C:\Repos\RCM
cd C:\Repos\RCM
powershell -ExecutionPolicy Bypass -File install.ps1
```

This builds RCM on your PC, installs it for you only and adds it to the Start menu. It needs no administrator. When there is a new version, RCM shows **Update available**. Click it, and RCM gets the new code from GitHub into this folder, the same as `git pull`, and builds it on your PC.

To look at it first with invented servers, run `dotnet run --project src/Rcm.App -- --demo`. It saves nothing and connects to nothing.

## First start

1. Enter the email of your Keeper account, and your region.
2. Approve the PC if Keeper asks for it, and enter the code from your second factor.
3. Enter your Keeper master password. RCM then offers Windows Hello for next time.
4. Choose **Add**, then **New environment**, and add your servers.

**Help** in RCM has the full documentation.

## Help

Ask under [Issues](https://github.com/KnudsenMorten/RemoteConnectManager/issues). Everyone can read them, so never write passwords, server names or addresses there, and look at your screenshots before you add them.

## Security

- RCM signs in to Keeper as you, with Keeper's own .NET SDK, and only to Keeper's own servers.
- Passwords are never shown or logged. None is saved on the PC, unless you turn on "Work offline". Then an encrypted copy is, and only your master password opens it.
- An account can only be used on servers in its own environment.
- A changed SSH host key is refused, and a wrong password stops the connection.
- RCM sends nothing about you, your servers or your accounts to Invardia.

The security is the same in Community and Pro. If you find a security problem, write to support@invardia.com and not in a public issue.

## Community and Pro

| | Community | Pro |
|---|---|---|
| For | One person | People who work together |
| Remote Desktop, SSH, environments and tiers | Yes | Yes |
| Security | The same | The same |
| Give others access to an environment | No | Yes |
| Share a single account | No | Yes |
| Set up environments from a file | No | Yes |
| Install on many PCs with a licence | No | Yes |
| Help | [Issues](https://github.com/KnudsenMorten/RemoteConnectManager/issues) here on GitHub | support@invardia.com |

Read about Pro, start a free 60-day trial or buy it on [invardia.com](https://invardia.com/products/remote-connect-manager/).

## Licence

[PolyForm Shield 1.0.0](LICENSE): free to use and change, also at work, but not to make a competing product.

Keeper is a trademark of its owner. Invardia is not connected with Keeper Security.
