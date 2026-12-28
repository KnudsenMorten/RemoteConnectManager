---
title: "Environments and tiers"
order: 300
version: "1.0.11"
verified: "2026-12-27"
---

An **environment** is a customer, a company or a part of your own organization. Its servers and accounts belong together, and an account can only be used on servers in its own environment.

## Tiers, if you want them

An environment shows its servers directly. If some servers need their own access, you can split the environment when you create it, or later with **Add from a list**:

| Folder | What belongs in it |
|---|---|
| **Tier 1** | Ordinary servers |
| **Tier 0** | The most important servers, such as domain controllers |

Each tier is a shared folder of its own in Keeper, so different people can have access to each. Otherwise the two work the same way, and you decide which accounts are used where.

## Import many servers

RCM can import a CSV file and an export from Rocket Remote Desktop. See **Import**.

## Your own login

Your own login is saved in your own Keeper vault, and nobody else sees it.

- Choose **Add**, then **My login**. The email you use for Keeper is filled in, and you choose the environments it belongs to.
- RCM then uses it by default on your Windows servers there.
- You can also turn on **Remember this login** when you connect to a server.
