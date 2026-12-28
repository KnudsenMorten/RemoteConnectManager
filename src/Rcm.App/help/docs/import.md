---
title: "Import"
order: 320
version: "1.1.3"
verified: "2026-12-27"
---

RCM reads the file on your PC and saves what you choose in your Keeper vault. You see what is new before anything is saved, and nothing is added twice.

| From | File | What you get |
|---|---|---|
| **A list of servers**, for example from Excel | `.csv` | Environments, folders and servers |
| **Rocket Remote Desktop** | `.rde` | Environments, folders, servers and accounts, without passwords |

Both are under **Add**. They are in both Community and Pro.

## A list of servers (CSV)

Choose **Add**, then **Import from CSV**. The first line names the columns:

| Column | What to write |
|---|---|
| **Name** | The name in the list. The column can also be called Server. |
| **Address** | The server's name or IP address. The column can also be called Host, Hostname or IP. |
| **Environment** | Where it belongs. The column can also be called Customer. You can leave it out if you right-click an environment and import from there. |
| **Folder** | Optional. Use `/` for a folder in a folder. |
| **Protocol** | Optional: RDP or SSH. Without it, RCM uses RDP. The column can also be called Type. |
| **Port** | Optional |

```text
Name,Address,Environment,Folder,Protocol,Port
SQL1,sql1.contoso.example,Contoso,Databases,RDP,
WEB1,web1.contoso.example,Contoso,Web/Linux,SSH,2222
```

The columns can be separated by comma, semicolon or tab. If a line is wrong, RCM tells you which one and imports nothing. RCM refuses a file that has a column with passwords.

One file can hold everything, also a thousand servers or more. **Environment** is the top level, and **Folder** makes the levels below it: `Web/Linux/Production` gives three folders in each other. RCM makes the environments and folders that are missing.

## Rocket Remote Desktop

In Rocket, export your connections to an `.rde` file **without a password** on the file. In RCM, choose **Add**, then **Import from Rocket**, and choose the environments you want.

- Remote Desktop and SSH connections are imported. Other types are left out, and RCM lists them afterwards.
- Accounts are imported without passwords, because Rocket encrypts them. Enter them in RCM.

## Other programs

RCM can't read files from other connection managers directly. If the program can save a list of servers, open it in Excel, name the columns as above, and import it as CSV.
