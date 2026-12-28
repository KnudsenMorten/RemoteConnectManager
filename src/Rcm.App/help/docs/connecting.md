---
title: "Connecting to servers"
order: 400
version: "1.0.11"
verified: "2026-12-27"
---

- **Double-click** a server to connect with its default account.
- **Right-click** a server and choose **Connect as** to use another account from the same environment.
- **Search** at the top finds servers and accounts in all environments. Ctrl+K takes you there.

Each session has its own tab. Use the buttons above the session to disconnect or reconnect. While RCM connects, a bar there shows what it is waiting for and for how long.

## More room for the server

- **Hide the list:** choose the button with three lines at the top left, or press Ctrl+B. Point at the left edge to see the list, and it hides again when you move away.
- **Full screen:** choose **Full screen** above the session, or press F11. Choose **Exit full screen** to go back.
- **Screen size:** the remote screen follows the size of the window. Choose **Screen size** above the session for a fixed size, such as 1920 × 1080. RCM then fits the picture to the window. Under **For all servers** you choose the same for all of them.

RCM remembers the list and the sizes on this PC.

## Clipboard and drives

Both are off until you turn them on for a server, under **Properties**. Printers, ports and smart cards are always off.

## The first SSH connection

The first time you connect to an SSH server, RCM shows its host key. Compare it with the server's own key before you trust it. If the key is different another time, RCM refuses to connect. If the server was reinstalled, open **Properties** and choose to forget the saved key.

## A wrong password

RCM stops the connection and tells you. It does not try again by itself, so an account is not locked out by repeated attempts.

## Favorites

Right-click a server and choose **Add to favorites**. Your favorites are at the top of the list, so you can connect quickly to the servers you use most. They are your own choice on this PC, and nobody else sees them.

## Get changes from Keeper

RCM reads Keeper when you unlock. Choose **Sync** to get later changes. The menu also shows when RCM last did it.

- **Quick sync** gets only what is new.
- **Full sync** reads everything again. Use it if something is missing.

## Work offline

Work offline lets you connect to your servers when Keeper can't be reached. It is off until you turn it on.

1. While you are online, choose **Sync**, then **Work offline**. Enter your Keeper master password.
2. Next time you unlock RCM, choose **Work offline** and enter the master password.
3. When Keeper can be reached again, choose **Sync**, then **Go online**.

RCM saves an encrypted copy of your servers, accounts and passwords on this PC, and replaces it at every sync. You can connect, but not change anything. The copy stops working after 7 days without a sync. Choose **Work offline** again and **Turn off** to delete it.

If your company's Keeper settings block offline use, you can't turn it on. If you change your master password, RCM turns it off at the next sign-in, and you can turn it on again.

## Open Keeper

Choose **Keeper** at the top to open Keeper in your browser. You sign in there as usual.

- **My vault** shows your records. Your own Keeper settings are in the account menu there.
- **Admin Console** is for users, teams and company settings. You need to be an administrator in Keeper.
