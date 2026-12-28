---
title: "Accounts and Windows Hello"
order: 500
version: "1.0.11"
verified: "2026-12-27"
---

An account has a name, a type, a user name and a password. RCM uses the password and can replace it, but never shows it.

| Type | Used for |
|---|---|
| **AD** | Windows servers in a domain |
| **Local** | An account on one Windows server |
| **SSH password** | Servers with SSH |

## Ask before an account is used

Open an account and choose **Ask for Windows Hello when this account is used**. You decide which accounts need it.

Right-click an environment and choose **Windows Hello** to decide how often RCM asks:

| Choice | What happens |
|---|---|
| **Each time** | You confirm every connection with such an account |
| **Once until RCM locks** | You confirm the first connection with such an account in that environment |
| **Never** | You do not confirm |

You can set it for one environment or as the default for all. Choosing a less strict setting must itself be confirmed. If Windows Hello is not available, your Keeper master password confirms instead.
