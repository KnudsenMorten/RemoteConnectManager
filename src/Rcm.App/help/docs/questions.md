---
title: "Questions and answers"
order: 700
version: "1.0.11"
verified: "2026-12-27"
---

### Do I need Keeper?

Yes, a Keeper account in Europe, the United States, Australia, Canada or Japan. You need Keeper Business (password manager), with at least 5 users. The subscription is separate and not included in RCM. Your Keeper vault is where RCM stores servers, accounts and passwords. Only if you turn on **Work offline**, an encrypted copy is also on your PC.

### Can Invardia see my servers or passwords?

No. RCM talks to Keeper and to your servers. Nothing about your servers, accounts or passwords is sent to Invardia.

### What happens to my sessions when RCM locks?

They stay connected but hidden. Unlock RCM to continue.

### Can I work without internet?

Yes, if you turned on **Work offline** beforehand. See **Connecting to servers**. Otherwise you need internet to unlock RCM, because it signs in to Keeper.

### Can I see a password in RCM?

No. Open the record in Keeper if you need to read it.

### Which servers can I connect to?

Windows servers with Remote Desktop, and servers with SSH.

### Windows or Defender blocks RCM. What do I do?

Ask your IT department. Many companies block programs that few people use, and a new version of RCM is always new to Microsoft. In Microsoft Defender it is the attack surface reduction rule **Block executable files from running unless they meet a prevalence, age, or trusted list criterion**. IT can add these exclusions, for that rule only:

```text
C:\Users\*\AppData\Local\RCM\App\*\RemoteConnectManager.exe
C:\Users\*\AppData\Local\RCM\Update\RCM-Setup-*.exe
C:\Users\*\AppData\Local\Temp\is-*.tmp\RCM-Setup-*.tmp
```

### What do I do if my phone with the second factor is lost?

Use another second factor or a recovery method you set up in Keeper. RCM has no way around Keeper's sign-in.

### How do I get support?

In RCM, choose **Help**, then **Support**. The page has a button that takes you to the right place. Never send a password or a code.
