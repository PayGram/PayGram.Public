# PayGram.Public

The .NET library for the **PayGram users API**, the HTTP API behind the PayGram Telegram bot. You can use it to:

- **get paid**: create invoices your customers pay from Telegram;
- **pay out**: issue vouchers (cashout) or transfer funds to a PayGram user;
- **be notified**: receive signed callbacks for every event on your account.

It also has deposits, withdrawals, swaps, statements and exchange rates.

The library targets `net10.0`. You don't need .NET to use the API: everything below is plain HTTPS + JSON. The [Node.js sample](samples/nodejs) shows how to call it with no library at all.

- [1. Get your keys](#1-get-your-keys)
- [2. Install](#2-install)
- [3. Quick start](#3-quick-start)
- [4. Responses, errors and idempotency](#4-responses-errors-and-idempotency)
- [5. Receiving updates: use the webhook, not polling](#5-receiving-updates-use-the-webhook-not-polling)
- [6. Verifying the callback signature](#6-verifying-the-callback-signature)
- [7. Sample projects](#7-sample-projects)
- [8. API reference](#8-api-reference)

---

## 1. Get your keys

You manage everything from the PayGram bot in Telegram, under **Settings**:

| What | Where | Used for |
|---|---|---|
| **API Token** | Settings → *Generate API Token* | Authenticates every API call, sent in the header `Authorization: Bearer <token>` (never in the URL). |
| **Sign Seed** | Shown with the API token, and in *Set Callback URL* | The key that signs the callbacks PayGram sends you. |
| **Callback URL** | Settings → *Set Callback URL* | Your HTTPS endpoint. PayGram POSTs your account's events to it. |

Since 2026-10-26 `GetUserInfo` no longer returns `uid` (the PayGram id of the account, internal): the field is left out of its JSON and `ResponseUserInfo.UID` stays `Guid.Empty`. It still returns your `signSeed`.

> ⚠️ **The API token can move the funds of your account.** Keep it on your server only. Never put it in a web page, a mobile app or a git repository. If it leaks, generate a new one from the bot.

**The token in the header (3.12, 2026-11).** The SDK sends the token in `Authorization: Bearer <token>` on `{base}{Method}`: the URL carries no secret, so the token no longer ends up in the logs of the web servers and proxies on the way. Nothing to change in your code: upgrade the library. The former form, the token in the URL path (`{base}{token}/{Method}`), is **deprecated** by PayGram: it still works for now (its answers carry a `Deprecation` header) and the date it stops working will be announced. Older SDKs use it: upgrade before that date. `PayGramBotClient.SendTokenInPath = true` (obsolete) keeps the old form for a server that does not take the header yet. A request with two different tokens in the header and in the URL is refused with HTTP 401, nothing executed (the SDK never sends both). New tokens are 43 characters (base64url, 256 random bits); the 256-character tokens generated before keep working: no need to regenerate them. Treat the token as an opaque string.

## 2. Install

The library isn't on NuGet yet. Clone it next to [CurrenciesLib](https://github.com/PayGram/CurrenciesLib), which it references as a sibling folder:

```bash
git clone https://github.com/PayGram/CurrenciesLib.git
git clone https://github.com/PayGram/PayGram.Public.git
```

Then reference the project from yours:

```xml
<ItemGroup>
  <ProjectReference Include="..\PayGram.Public\PayGram.Public.csproj" />
</ItemGroup>
```

## 3. Quick start

```csharp
using CurrenciesLib;
using PayGram.Public;
using PayGram.Public.Client;
using PayGram.Public.Requests;
using PayGram.Public.UserAPI;

var paygram = new PayGramBotClient("YOUR-API-TOKEN"); // production by default

// Get paid: create an invoice and send PayUrl to your customer
var invoice = await paygram.IssueInvoiceAsync(new IssueInvoiceRequest
{
    Amt = 10m,
    CurSym = Currencies.USDT,
    Cd = "order-1234",          // your reference, returned in the payment callback
});
if (invoice.Success)
    Console.WriteLine($"Pay here: {invoice.PayUrl}");

// Pay out: issue a voucher (cashout) and give RedeemUrl to the person to pay
var voucher = await paygram.TransferCreditAsync(new TransferCreditRequest
{
    To = null,                  // no recipient = create a voucher
    Amt = 5m,
    CurSym = Currencies.USDT,
    Unique = "cashout-5678",    // idempotency key, see below
    Cd = "cashout-5678",
});
if (voucher.Success)
    Console.WriteLine($"Redeem here: {voucher.RedeemUrl} (code {voucher.FriendlyVoucherCode})");
else if (voucher.ResponseCode == ResponseCodes.ResponseUniqueRequestViolation)
    // not final: resend it with the same Unique, never a new one
    Console.WriteLine($"Not final (551): {voucher.Message}");
else if (voucher.ResponseCode == ResponseCodes.UniqueKeyReusedForOtherRequest)
    // this Unique is already used for a different request: nothing done now; check that one before using a new key
    Console.WriteLine($"Key already used (560): {voucher.Message}");
```

- **Invoice flow.** Your customer opens `PayUrl` in Telegram and pays. A payment request **expires 30 minutes after its creation** (`ExpiresUtc` in the response): after that it is `Expired`, a payment is refused with `ResponseCodes.InvoiceExpired` (555) and you receive an `InvoiceExpired` callback, so create a new one for a customer who comes back later. Your callback URL then receives an `InvoiceInfoCredited` callback, whose `callbackData` is your `Cd`. **Fulfil the order on that callback**, not when the customer comes back to your site.
- **Voucher flow.** The amount leaves your balance as soon as the voucher is created; you receive a `MoneySent` callback. Whoever opens `RedeemUrl` gets the funds on their PayGram account.

## 4. Responses, errors and idempotency

Every response has the same envelope:

| Field | Meaning |
|---|---|
| `ResponseCode` | `200` means OK. Any value **≥ 400** is an error (`Success` is `false`). |
| `Message` | A human-readable explanation of the error. |
| `ReplayedResponse` | `true` when the response is the stored result of an earlier request with the same idempotency key, or a final failure closed by the server (see below). |

| Code | Name | What to do |
|---|---|---|
| 200 | `ResponseOK` | Done. |
| 500 | `ResponseGenericError` | Read `Message` (invalid token, invalid parameters…). For an operation with an idempotency key, resend the same request with the same key, never a new key (see **Idempotency** below). With `ReplayedResponse` true it is final: do not resend it, contact support. |
| 550 | `ResponseServerUpdating` | The server is being updated. Retry in a minute. |
| 551 | `ResponseUniqueRequestViolation` | Not final: the request with that idempotency key is still running, or its outcome could not be confirmed (it may have gone through). Resend the same request with the same key a few seconds later, never a new key. |
| 552 | `AuthError` | Your token isn't allowed to do this. |
| 553 | `NotFound` | The user or invoice doesn't exist. Codes that don't exist are limited: after 10 within an hour, every lookup by code (`InvoiceInfo`, `PayVoucher`, `RedeemVoucher`) is refused with 500 for an hour, for all the tokens of the account. Don't retry a code answered 553. |
| 554 | `NotEnoughFunds` | Your balance is too low. Since 2026-10 also `PayVoucherAsync` (PayVoucherV2) answers 554 when the balance does not cover the invoice (it answered 500 `ResponseGenericError`): if you matched that 500 by its message, match 554. |
| 557 | `OutgoingSuspended` | The account is under review: its outgoing operations (withdrawals, transfers and vouchers, payments, red envelopes) are suspended. Final: nothing moved, do not resend. Contact support. |
| 558 | `QuoteChanged` | The rate moved against you between the simulation and the execution: a swap sent with `MinRcv` would give less than that. Nothing moved. Simulate again and, if the new amount is fine, send it with a **new** key. |
| 559 | `SwapUnavailable` | Internal (the PayGram bot's payment with an automatic swap): the swap from the chosen currency cannot be done now (pair, rate, limits, liquidity). Nothing moved. |
| 560 | `UniqueKeyReusedForOtherRequest` | The idempotency key is already registered for a **different** request (other parameters, or another operation). This call did nothing; the request first sent with that key is untouched and **may have gone through**. Do not resend this call with the same key (it answers 560 again). Look the key up with `CheckUniqueAsync` first; only if that operation is not the one you want, send yours with a **new** key. Before that release it was a 551 with "already registered for a different request" in its message (see **Upgrading to 3.7**). |

The library methods never return `null` for a communication error, nor throw on an answer they cannot read. For a call that moves money (`TransferCreditAsync`, `SwapAsync`, `WithdrawAsync`, `PayVoucherAsync`, `RedeemVoucherAsync`) a lost or unreadable answer is 551: the operation may have gone through, resend the same request with the same key (`RedeemVoucherAsync` has no key: resend the same request, see below). Only an HTTP 400, 401, 404, 405, 413 or 415 means PayGram refused the call before it ran (`ResponseGenericError`): that attempt was not executed: fix the call and send it again with the same key. For the other calls a lost or unreadable answer is `ResponseGenericError`. Always check `Success`.

**Every 551 is not final**, whatever its message: resend the same request with the same key (`RedeemVoucherAsync`: see below). If the same 551 keeps coming for more than a few minutes, stop resending and contact support; never use a new key.

**`CheckUniqueAsync` is not a step of a retry**: it only looks a key up and executes nothing. Use it when you no longer want the operation (for example the order was cancelled) and only want to know whether it went through, when you lost the request data and cannot resend it identically, or for an operation sent before version 2.6 (its key is not recognised: look it up by invoice id or callback data) or whose answer was lost with an SDK before 3.3 (see below).

`RedeemVoucherAsync` has no key, but a resend never redeems twice. Before redeeming a code for a customer, look it up with `CheckUniqueAsync`: accept only a voucher not yet redeemed (`Info.IsRedeemed` false), or a red envelope you did not create and have no entry in. After a 551 or no answer, resend it.

**A resend of a redeem that already went through (3.8).** It stays a refusal (500 `ResponseGenericError`, never a second success: crediting on every success would credit twice), and since 3.8 it tells you what the lost answer said. When the code was already redeemed **by this same user** (for a red envelope: it already took its share), the answer carries `RefusalReason` `AlreadyRedeemedByYou` (`refusalReason` in JSON, one of `RedeemRefusalReasons`) and the original redemption:

| Field | On a success | On `AlreadyRedeemedByYou` |
|---|---|---|
| `invoiceCode` | the code redeemed | the same |
| `redeemedAtUtc` | now | when it was redeemed |
| `received`, `fees`, `credited`, `newBalance` | what was credited now | 0: nothing was credited now |
| `originalCredited`, `originalFees`, `originalCurrency` | absent | what the original redemption credited |

**Deduplicate by code.** Credit a voucher or red envelope code at most once per user on your side, whatever told you about it: a RedeemVoucher success, or a callback. Some credits reach you only as a callback, which carries the same `invoiceCode`: the automatic return of an unclaimed voucher to its sender, the remainder of a red envelope given back to its creator, and every credit if you book them from callbacks. So keep the codes you credited, per user. On a success, credit `credited` if that code is not credited yet. On `AlreadyRedeemedByYou`: if you have not credited that `invoiceCode` for this user yet (its success was lost), credit `originalCredited` once; if you have (from the success or from a callback), do not credit it again. Anyone else who sends a code already redeemed gets the plain "already redeemed" refusal, with no reason and no detail of who redeemed it. The fields are absent on every other answer (`redeemedAtUtc` also on the rare success whose credit could not be read back) and an older SDK ignores them; the response code and every field the answer had before are unchanged. The sender of a voucher who took it back, or the creator of a red envelope who closed it, gets the same answer for its own take-back. If a resend fails with anything else (any other 500), look the code up again with `CheckUniqueAsync`. A voucher was redeemed into your account when `Info.IsRedeemed` is true, `Info.ToUser` is your Telegram id and `Info.ToClientId` your client id, and its sender (`Info.FromUser` with `Info.FromClientId`) is there and is not you (that would be a recall). A red envelope (`ResponseRedEnvelopeInvoiceInfo`) when its `Redeemers` have an entry with your Telegram id and client id and you are not its creator (`Info.FromUser`). Right after a 551 it may still be running: if it is not redeemed yet, check again a minute later. Credit a voucher code at most once on your side.

**Upgrading to 3.7: a key reused for a different request is 560, no longer 551 (contract change).** The server answers it so from the release of 3.7, whatever SDK version you use.
- Until now an idempotency key sent again with other parameters (another amount, receiver, currency, callback data…) or for another operation was answered 551 `ResponseUniqueRequestViolation`, the code of "not final, resend with the same key", with *already registered for a different request* in its message. It is now answered **560 `UniqueKeyReusedForOtherRequest`**, on every call that takes a `Unique`: `TransferCredit`, `Swap` and `Withdraw`. Nothing else changes: the same request resent with the same key is still replayed or completed, and every other 551 is still "not final, resend with the same key".
- If you matched the 551 message text, match the code 560 instead. The message stays similar, but don't rely on it.
- **Never turn "not 551" into "send it with a new key".** A 560 does not mean that nothing happened: the request first sent with that key may have gone through. Look it up with `CheckUniqueAsync` before sending a new key. A common cause is a resend that changed a field, such as a timestamp in `Cd`: a resend must be identical.
- With an SDK before 3.7, the code arrives as the number 560, which `ResponseCodes` does not name (`Success` is false). It is not a 551, so code that resends every 551 no longer loops on it.

**Upgrading to 3.3.**
- A lost answer of a call that moves money is now 551, not `ResponseGenericError`: resend with the same key, never a new one.
- `TransferMoneyAsync` is obsolete (its `bool` cannot say "not confirmed"): use `TransferCreditAsync`. It now sends the key and the callback data in the body, so a value containing `+`, `&`, `#` or `%` reaches PayGram whole, unlike before. A transfer whose answer was lost before 3.3: check it with `CheckUniqueAsync` (or the statement) first, never resend it with a new key. If its key or callback data contained `+`, `&`, `#` or `%`, 3.2 sent them altered: neither a `NotFound` nor a 551 "different request" proves it did not run, and for such a key a resend through 3.3 is a new request too: resend it only if the statement shows it did not go through.

**Idempotency.** Every call that moves money (`TransferCredit`, `Swap`, `Withdraw`) takes a `Unique` key, at most 64 characters. Generate the key **before** the call and store it with your operation. After a 500, a 551 or no answer at all, resend the **same** request with the **same** key: the operation runs at most once. You get its answer (`ReplayedResponse` true), or, if it failed without moving money, it runs again. The exception is a transfer whose voucher went back to its sender before it reached the receiver: final, the same key only answers it again, a new transfer needs a new key. The same key with other parameters, or for another operation, is refused with 560 `UniqueKeyReusedForOtherRequest` (nothing done by that call: check the key with `CheckUniqueAsync` before using a new one). Never retry with a new key: that would be a second operation. A 500 with `ReplayedResponse` true is final: do not resend it, contact support. `CheckUniqueAsync` only looks a key up (see above and the API reference, section 3.4). Keys stay valid when you regenerate your API token.

**Payer reference (optional, 3.4).** When you send a transfer on behalf of one of your own users, put your id of that user in `PayerRef` (`payerRef` in JSON), at most 64 characters: an opaque reference such as your internal user number, never a name, an e-mail or a phone number. Leading and trailing blanks are trimmed; a reference with a control character or an invisible one (Unicode format characters: zero-width spaces and joiners, bidi controls, soft hyphen) is refused, nothing sent; references are compared case-insensitively. It is **write-only**: PayGram stores it with the transfer for its compliance checks (many of your users sending to the same PayGram user), only PayGram's admins see it, and it is never returned in any response or callback, to you included. It is never used as an identity or an authorization, and a request without it works as before. It is part of the request: a resend with the same `Unique` must carry the same `PayerRef`.

**Payer reference on an invoice (optional).** `IssueInvoiceRequest` takes the same optional `PayerRef`: your id of the end user the invoice is for (the customer whose order or account the payment goes to), with the same rules: at most 64 characters, an opaque reference, no control or invisible characters (refused, nothing created), write-only (never returned in any response or callback, `InvoiceInfo` and `CheckUnique` included), seen only by PayGram's admins, never an identity nor an authorization. An invoice without it works as before.

**Account under review (557, 3.4).** When PayGram's compliance suspends a user's outgoing operations, Withdraw, TransferCredit (and vouchers), PayVoucher and red envelopes answer `OutgoingSuspended` (557): final, nothing moved; do not resend it, with the same key or a new one. The user contacts support. The suspension is a state of the account that lasts until a PayGram admin releases it: retrying never lifts it. Receiving, deposits, swaps and the balance keep working.

**Why a withdraw was refused (`refusalReason`, 3.6).** A withdraw PayGram refuses before debiting anything answers as before, 500 `ResponseGenericError` with an English `Message`, and now also carries `RefusalReason` (`refusalReason` in JSON), a machine-readable tag to branch on instead of matching the message text (which may change). It is a string, one of `WithdrawRefusalReasons`:

| `refusalReason` | Meaning | Extra fields |
|---|---|---|
| `AmountBelowMinimum` | The amount is below the minimum for this currency and network. | `minAmount`, `maxAmount` |
| `AmountAboveMaximum` | The amount is above the maximum for this currency and network. | `minAmount`, `maxAmount` |
| `AddressNotWhitelisted` | The user has an address whitelist and the destination (address, currency, network) is not in it. | |
| `OwnDepositAddress` | The destination is the user's own PayGram deposit address: the money is already in the balance. | |
| `NetworkNotSendable` | The method cannot be sent: not a crypto on TRC20 or BEP20 (also an empty crypto address, or a bank method). Only the network is checked: another crypto on TRC20 or BEP20 passes this check and may get `NoProvider` (in practice PayGram sends USDT and PHPT). | |
| `CurrencyNotAccepted` | The request names no currency PayGram knows: a fault in the request. | |
| `NoProvider` | No withdraw provider handles this currency and network now (also a crypto on TRC20 or BEP20 that PayGram does not send): try again later. | |

Nothing was debited. Resending the same request gets the same refusal until its cause changes (a different amount or destination is a different request: use a new key). The fields are absent on a success and on every other failure, and an older SDK simply ignores them. Treat a value you do not know, or no value, as a generic refusal and show `Message`. Purely additive: the response code stays 500, and every field the answer had before is still there with the same value (`message`, `type`, `responseCode`, `success`, and the zero `newBalance`, `expectedFee`, `withdrawnAmount`, `amountWillReceive`, `invoiceCode` of a failed withdraw).

**Amounts** are decimals. In JavaScript, don't use floating-point arithmetic on balances; use integer minor units or a decimal library.

## 5. Receiving updates: use the webhook, not polling

There are two ways to learn that something happened on your account, for example an invoice was paid, a voucher was redeemed or a deposit arrived:

1. **Webhook (recommended):** set a **Callback URL** in the bot, and PayGram POSTs each event to it as it happens.
2. **Polling:** call `GetUpdatesAsync()` periodically, and PayGram returns the events not delivered yet.

**Use the webhook.** Polling is only a fallback, for example while you can't expose an HTTPS endpoint yet.

| | Webhook | Polling |
|---|---|---|
| Latency | Immediate | Up to your polling interval |
| Requests | One per event | Constant, even when nothing happens |
| Rate limit | Doesn't count against your API quota | Uses your quota: currently 300 requests/minute per token, shared with your real calls |
| Missed events | PayGram retries for you (see below) | Events are marked delivered as soon as they are returned, so a response lost in transit can lose them |
| Authenticity | HMAC-signed by PayGram | Only as trusted as your API call |

Push and polling read **the same queue**: an event delivered by one isn't returned by the other. Pick one mechanism, and don't poll while your webhook is working.

### How callbacks are delivered

- **Request format.** Each event is an HTTPS `POST` with a JSON body. Field names are camelCase and enums are numbers. The request carries the signature headers described in [section 6](#6-verifying-the-callback-signature).
- **Acknowledge with a 2xx.** Any 2xx status marks the event as delivered. Anything else, a timeout or a connection error makes PayGram **retry every 5 minutes for up to 15 days**.
- **Events arrive in order.** While an event of your account is failing, the later ones wait behind it. A broken endpoint delays all your notifications, so monitor it.
- **Delivery is at least once.** The same event can arrive twice, for example when your 200 was lost. Every callback has an `id`: store the ids you've processed and ignore duplicates. Still answer them with 200.
- **Answer quickly.** Verify the signature, store the event, reply 200, then do the slow work, such as emails or fulfilment, in the background.
- **Source IP.** Callbacks come from `94.23.121.193` (IPv4 only: your callback URL must be reachable over IPv4). If your endpoint is behind an allow-list, allow it. The address can change if the service moves to another server: a change will be announced in advance. An allow-list does not replace the signature check.

`CancelPendingCallbacksAsync()` drops every pending push, for example after a misconfigured URL piled up a backlog. It's meant for development: in production you would lose payment notifications.

### Callback types

The body carries the type in `callbackType` (a number; `UserCallbackInfo.CallbackType` in C#). It is also given by which object is not null:

| Type | Object | When |
|---|---|---|
| `InvoiceInfoCredited` (2) | `invoiceInfo`, with `transactionAmount > 0` | Money came in on an invoice: one of your invoices was paid, or a voucher you redeemed was credited. `callbackData` is the `Cd` of your invoice. `userIdInClientFrom` + `fromClientId`: who paid (or who sent the voucher). |
| `InvoiceInfoDebited` (5) | `invoiceInfo`, with `transactionAmount ≤ 0` | Money left on an invoice: you paid an invoice, or a voucher you sent was redeemed. `userIdInClientFrom` + `fromClientId`: whom you paid, or who redeemed. |
| `MoneySent` (4) | `moneySentInfo` | You sent a transfer or funded a voucher. Includes `voucherCode` and `redeemUrl`; for a direct transfer `userCliToId` + `toClientId`: who received it. |
| `BalanceInfo` (0) | `balanceInfo` | Your balance changed for another reason, for example a crypto deposit credited, or you received a direct transfer: `userIdInClientFrom` + `fromClientId` say who sent it. |
| `WithdrawInfo` (1) | `withdrawInfo` | A withdrawal changed status. Once Completed, `adminResponse.adminResponse` is the transaction hash, or, once PayGram enables internal routing, `internal:<withdrawal id>` (the `InvoiceCode` of the withdraw answer) when the destination was another user's PayGram deposit address: completed inside PayGram, nothing on chain: `adminResponse.networkFee` is 0, but the user is still charged the `Fees` quoted at creation (kept by PayGram, not refunded) and the receiver gets `Amount - Fees`. A withdrawal to the user's own PayGram deposit address is refused, nothing debited. |
| `ReportReady` (6) | `reportInfo` | A statement export you booked is ready. |
| `InvoiceExpired` (7) | `expiredInfo` | A payment request you issued expired unpaid (30 minutes after its creation): status `Expired` (10), it cannot be paid any more, no money moved. `callbackData` is the `Cd` of your invoice; issue a new one if the customer still wants to pay. |

Example body:

```json
{
  "id": 918273,
  "dateUtc": "2026-10-18T12:00:00Z",
  "timestamp": 1792324800,
  "callbackData": "order-1234",
  "userCliId": "123456789",
  "invoiceInfo": {
    "invoiceCode": "8a6f0d2e-5b1c-4c1e-9d55-0b6e0a1f2c3d",
    "friendlyVoucherCode": null,
    "transactionAmount": 9.9,
    "fees": 0.1,
    "currency": 5,
    "balance": 152.4,
    "userIdInClientFrom": "987654321",
    "fromClientId": 2
  },
  "balanceInfo": null,
  "moneySentInfo": null,
  "withdrawInfo": null,
  "reportInfo": null,
  "callbackType": 2,
  "hash": "…deprecated, ignore…"
}
```

`currency` is the `Currencies` enum number: 1 BTC, 2 ETH, 5 USDT, 11 PHPT, 16 BNB, 17 TRX, 18 USDC… (see `CurrenciesLib`).

### Who is on the other side

Every callback about a movement names the **counterpart**, as the integration that owns that user knows it, together with the PayGram client it belongs to:

| Callback | Counterpart fields | Meaning |
|---|---|---|
| credited invoice | `userIdInClientFrom`, `fromClientId` | who paid your invoice; for a voucher you redeemed, who sent it |
| debited invoice | `userIdInClientFrom`, `fromClientId` | who redeemed your voucher (yourself on a recall); for an invoice you paid, whom you paid |
| money sent | `userCliToId`, `toClientId` | who received your direct transfer (null for a voucher) |
| balance | `userIdInClientFrom`, `fromClientId` | who sent you a direct transfer |

The client id tells you whose user base the id comes from: when it equals your own client id (`clientId` in `GetUserInfo`), the user id is one of your users, for example a Telegram id for users of the PayGram bot; otherwise the user belongs to another PayGram integration and the id lives in that integration's namespace. Use the pair to match payments and cashouts to your own records and to spot anomalies, for example the same payer across many accounts. The counterpart is disclosed only to the two sides of a movement, never to someone who merely holds an invoice code: `InvoiceInfo` returns the parties (`fromUser`, `toUser`, `originatingUser`, each with its `...ClientId`) only to a caller involved in the invoice.

### The identifiers of every movement (3.9)

Every answer and callback about money moving carries the identifiers of the movement, so you can record it and recognise it later. They are **added, never changed**: a field is absent (not `null`) when it does not apply and in callbacks or replayed answers stored before 3.9, every field a callback or answer had before is unchanged, and the signature covers the whole body as received, so it verifies as before. PayGram's internal transaction ids are never given.

- `invoiceCode`: the code (guid) of the invoice the movement belongs to, the same code `GetStatement` shows for that entry (`invoice.guid` of the `StatementEntry`).
- `friendlyVoucherCode`: the 12-character friendly code of the same invoice (`invoice.friendlyVoucherCode` in the statement). Absent for an invoice created before 2023-12-20.
- `depositId` (crypto deposits only): the identifier of one deposit, the same in its callback and in its statement entry. **Use it to deduplicate deposits.**
- `txHash` (on-chain crypto deposits only): the hash of the blockchain transaction that paid the deposit address, to check it on a block explorer. It is **not unique per deposit** (one transaction can pay more than one deposit): never use it as a key. A deposit from another PayGram user routed internally has no `txHash` (nothing went on chain).

Callbacks:

| Callback | `invoiceCode` / `friendlyVoucherCode` of | Also |
|---|---|---|
| `InvoiceInfoCredited` / `InvoiceInfoDebited` | the payment request, voucher or red envelope (both as before) | `invoiceInfo.swap.invoiceCode` / `.friendlyVoucherCode`: the swap of a payment with an automatic swap (payer only) |
| `MoneySent` | the voucher of the transfer, or the red envelope created (`invoiceCode` new, the same as `voucherCode`) | |
| `BalanceInfo`, direct transfer received | the voucher of the transfer (new) | |
| `BalanceInfo`, crypto deposit credited | the **deposit account** that received it (new) | `depositId`, `txHash` (new) |
| `BalanceInfo`, deposit from another PayGram user routed internally | the receiver's own deposit account (new; never anything of the sender) | `depositId` (new), no `txHash` |
| `WithdrawInfo` | the withdrawal (new; `invoiceCode` is the same as `info.withdrawId`) | |

**Removed in 3.9:** `withdrawInfo.info.internalId`, an internal database id, is no longer sent (the `WithdrawInfo.InternalId` property stays in the SDK, obsolete, always 0). Identify a withdrawal by `info.withdrawId` / `invoiceCode` or by `friendlyVoucherCode`.

Answers (new in 3.9 unless marked):

| Call | Fields |
|---|---|
| `TransferCreditAsync` | `invoiceCode` (= `voucherCode`), `friendlyVoucherCode` (as before) |
| `WithdrawAsync` | `invoiceCode` (as before), `friendlyVoucherCode` |
| `SwapAsync` | `invoiceCode`, `friendlyVoucherCode` of the swap (the code of its two statement entries), on a success and its replay; absent on a simulation and on a failure |
| `PayInvoice` / `PayVoucherAsync` with an automatic swap | `swap.invoiceCode`, `swap.friendlyVoucherCode` (the swap's own, not the paid invoice's, which stays the answer's `invoiceCode`) |
| `RedeemVoucherAsync` (voucher or red envelope share) | `friendlyVoucherCode` of the voucher or envelope, on a success |
| `DepositCreditAsync` | `invoiceCode`, `friendlyVoucherCode` of the deposit account bound to the returned address |
| `GetStatementAsync` | `depositId` on the deposit entries (`entryType` 1) |
| `IssueInvoice`, `CreateRedEnvelope` | `invoiceCode`, `friendlyVoucherCode` (as before) |

**How to recognise each movement:**

| Movement | Recognise it by |
|---|---|
| Voucher, red envelope, payment request | its `invoiceCode` (or `friendlyVoucherCode`): the same in the answer, the callbacks and the statement |
| Withdrawal | its `invoiceCode` (= `info.withdrawId`) or `friendlyVoucherCode`, on every status callback |
| Swap | its `invoiceCode` or `friendlyVoucherCode`, on both statement entries |
| Crypto deposit | its `depositId` (callback and statement). `invoiceCode` / `friendlyVoucherCode` name the deposit **account**, the same for every deposit to its address; `txHash` is the public on-chain check, not a key |
| A callback delivered twice | its `id` (each callback has its own; the user's and the client's copy of the same movement have different ids) |

> **Note: DepositCredit and `Cd` (callback data).** The deposit address is **permanent per user** (and token): every later `DepositCreditAsync` for the same token returns the same address, bound to the same deposit account. The `Cd` of the **first** request is kept for every deposit to that address and **cannot be changed**: a later request's `Cd` is ignored. Use `Cd` only to identify the user on your side (for example your user id), never for a single order or payment. To recognise each deposit use `depositId` (and `txHash` for an on-chain one); use `invoiceCode` / `friendlyVoucherCode` for the account. A deposit of another token sent to the same address is credited to the user's account for that token, with its own codes.

> **Note: `RedeemUrl`.** The PayGram API does not build a redeem link for its own integrators, on purpose: it does not depend on Telegram, and the page or app a voucher is redeemed from is the integrator's business (redeem the code with `RedeemVoucher`). `RedeemUrl` (TransferCredit answer, `MoneySent` callback, CreateRedEnvelope answer) is filled only by the PayGram **bot** API, the one this library's `PayGramBotClient` calls, with a Telegram link to the PayGram bot; a direct integrator of the PayGram API gets it empty.
## 6. Verifying the callback signature

**Always** verify the signature before trusting a callback: your callback URL is public, and anyone can POST to it.

PayGram adds two headers:

| Header | Value |
|---|---|
| `X-PayGram-Timestamp` | Unix time, in seconds, when the request was sent |
| `X-PayGram-Signature` | `HEX( HMAC-SHA256( key = Sign Seed, message = "{timestamp}.{raw body}" ) )`, in uppercase |

The rules:

- **Sign the raw body.** Compute the HMAC over the exact bytes you received, **before** parsing the JSON. Re-serializing changes the bytes and breaks the check.
- **The key is your Sign Seed as text, in lowercase** (it's a GUID).
- **Reject old requests.** Refuse a timestamp more than **600 seconds** away from your clock, to block replays. Keep your server clock synced (NTP).
- **Compare in constant time.**

In C# all of this is one call:

```csharp
// ASP.NET Core minimal API
app.MapPost("/paygram/callback", async (HttpRequest http) =>
{
    using var reader = new StreamReader(http.Body);
    string body = await reader.ReadToEndAsync();

    if (!CallbackSignature.Validate(signSeed.ToLowerInvariant(),
            http.Headers[CallbackSignature.TIMESTAMP_HEADER],
            http.Headers[CallbackSignature.SIGNATURE_HEADER],
            body))
        return Results.Unauthorized();

    var cb = JsonConvert.DeserializeObject<UserCallbackInfo>(body);
    // ... dedupe on cb.Id, store, then reply
    return Results.Ok();
});
```

In Node.js:

```js
import crypto from "node:crypto";

function verify(signSeed, headers, rawBody /* Buffer */) {
  const ts = headers["x-paygram-timestamp"], sig = headers["x-paygram-signature"];
  if (!ts || !sig || Math.abs(Date.now() / 1000 - Number(ts)) > 600) return false;
  const expected = crypto.createHmac("sha256", signSeed.toLowerCase())
    .update(`${ts}.`).update(rawBody).digest("hex").toUpperCase();
  return expected.length === sig.length &&
    crypto.timingSafeEqual(Buffer.from(expected), Buffer.from(sig.toUpperCase()));
}
```

The `hash` field in the body is **deprecated**. It doesn't cover the payload and can be replayed, so use the headers.

## 7. Sample projects

Two ready-to-run samples do the same three things:

- `POST /invoices` creates an invoice and returns its `payUrl`.
- `POST /cashouts` issues a voucher and returns its `redeemUrl`.
- `POST /paygram/callback` receives the callbacks: it verifies the signature, ignores duplicates and logs payments.

| | Folder | Requires | Configure | Run |
|---|---|---|---|---|
| C# | [`samples/csharp/PayGram.Sample`](samples/csharp/PayGram.Sample) | .NET 10 SDK, and CurrenciesLib cloned next to this repo ([section 2](#2-install)) | `appsettings.json` → `PayGram:ApiToken`, `PayGram:SignSeed` | `dotnet run` (listens on http://localhost:5080) |
| Node.js | [`samples/nodejs`](samples/nodejs) | Node 18+, no npm packages | `config.json` → `apiToken`, `signSeed` | `npm start` (listens on http://localhost:5081) |

Instead of editing the files, you can pass the keys as environment variables:
- C#: `PayGram__ApiToken`, `PayGram__SignSeed`.
- Node: `PAYGRAM_API_TOKEN`, `PAYGRAM_SIGN_SEED`.

This keeps them out of git. **Don't commit real keys.**

### Try it

```bash
# create an invoice of 1 USDT, open the returned payUrl in Telegram and pay it
curl -X POST http://localhost:5080/invoices -H "Content-Type: application/json" -d '{"amount": 1, "currency": "USDT"}'

# issue a 1 USDT voucher, open redeemUrl from another Telegram account to redeem it. "id" is your id of the cashout: a retry
# with the same id never pays twice. A 202 means not final: retry with the same id, and if it keeps coming for minutes
# contact support, never a new id. A 409: that id was already used for a different cashout. A 502: retry with the same id
# (once the cause is fixed), never a new one; a 500 replayed is final: contact support
curl -X POST http://localhost:5080/cashouts -H "Content-Type: application/json" -d '{"amount": 1, "currency": "USDT", "id": "cashout-1"}'
```

(Use port 5081 for the Node sample. In PowerShell, call `curl.exe` and escape the inner quotes, or use `Invoke-RestMethod`.)

### Receiving the callbacks on your PC

PayGram must reach your endpoint over the internet. While developing, expose the local port through an HTTPS tunnel:

```bash
cloudflared tunnel --url http://localhost:5080
# or
ngrok http 5080
```

Then, in the bot, go to **Settings → Set Callback URL** and enter `https://<your-tunnel-host>/paygram/callback`. Pay one of your invoices: the sample prints a `PAID:` line with your order id.

In production, use your own HTTPS domain. If the endpoint was unreachable for a while, you don't have to do anything: PayGram keeps retrying, as described in [section 5](#5-receiving-updates-use-the-webhook-not-polling).

## 8. API reference

The production base URL is `https://pubapi.paygr.am/PayGramUsers/`, and every call is `POST {base}{Method}` with a JSON body and the header `Authorization: Bearer {apiToken}` (the former `POST {base}{apiToken}/{Method}` is deprecated, see section 1). Request field names are case-insensitive. Enums can be sent as names (`"USDT"`) or numbers. Responses are camelCase, with enums as numbers.

| `PayGramBotClient` method | API method | Body | Returns |
|---|---|---|---|
| `IssueInvoiceAsync(IssueInvoiceRequest)` | `IssueInvoiceV2` | `amt`, `curSym`, `cd`, optional `payerRef` | `ResponseIssueInvoice`, with `payUrl` |
| `TransferCreditAsync(TransferCreditRequest)` | `TransferCreditV2` | `to` (Telegram id, or null for a voucher), `amt`, `curSym`, `unique`, `cd`, optional `payerRef` | `ResponseTransferCredit`, with `redeemUrl` |
| `GetInvoiceInfo(Guid)` | `InvoiceInfo` | query `invguid` | `ResponseInvoiceInfo` |
| `CheckUniqueAsync(CheckUniqueRequest)` | `CheckUnique` | `query`: invoice id, voucher code, callback data or unique key | `ResponseCheckUnique` |
| `PayVoucherAsync(PayVoucherRequest)` | `PayVoucherV2` | | `ResponseInvoiceInfo` |
| `RedeemVoucherAsync(RedeemVoucherRequest)` | `RedeemVoucherV2` | | `ResponseTopUpReceived`, with `invoiceCode`, `friendlyVoucherCode` and `redeemedAtUtc` (a resend after it went through: `refusalReason` `AlreadyRedeemedByYou`; credit a code at most once, see section 4) |
| `DepositCreditAsync(...)` | `DepositCredit` | query `amt`, `cursym`, `network`, `cd` | `ResponseTopUp` (crypto deposit address, permanent per user and token, with `invoiceCode` / `friendlyVoucherCode` of its deposit account; `cd` is kept from the first request only: see section 5) |
| `WithdrawAsync(WithdrawRequest)` | `WithdrawV2` | | `ResponseWithdrawAccepted` |
| `SwapAsync(SwapRequest)` | `SwapV2` | | `ResponseSwap` |
| `GetStatementAsync(GetStatementRequest)` | `GetStatementV2` | | `ResponseStatement` (each entry carries `balanceAfter`; no `transactionId`, see below) |
| `GetExchangeRatesAsync()` | `GetExchangeRates` | | `ResponseGetExchangeRates` |
| `Convert(src, dest, amount)` | `Convert` | | the converted amount (a quote: nothing is moved) |
| `GetUpdatesAsync()` | `GetUpdates` | | `ResponseGetUpdates` (polling fallback, see [section 5](#5-receiving-updates-use-the-webhook-not-polling)) |
| `CancelPendingCallbacksAsync()` | `CancelPendingCallbacks` | | development only |

**Exchange rates (3.5).** `ResponseGetExchangeRates.Rates[base][quote]` is the price of one `base` in `quote`, with its spreads and `UpdatedUTC`. Besides the pairs PayGram quotes directly, the answer also lists the pairs it can only compute by chaining fresh quotes (for example USD/PHPT and its inverse PHPT/USD, when there is no fresh direct quote for them): those carry `Derived` true (`derived` in JSON) and `Path`, the currencies crossed from the base to the quote included. The route depends on the quotes available at that moment: read it from `Path`, never assume one. A derived price is the product of its legs, each spread is compounded as `1 - Π(1 - spread)`, `UpdatedUTC` is the oldest leg, and it is the rate a `Convert` of that pair uses at that moment. A pair whose leg is missing or expired is simply not listed: no rate is ever invented. Direct quotes are written exactly as before (no `derived`, no `path`), so an older SDK reads the answer unchanged and simply ignores the two fields.

**Statement entries without `transactionId` (3.10).** `GetStatementV2` no longer returns `transactionId` in its entries: it was the id of PayGram's internal ledger transaction, internal-only, and nothing should rely on it. The field is left out of the JSON; `StatementEntry.TransactionId` is obsolete, never read from or written to the JSON, and stays `Guid.Empty` (kept so that code reading it still compiles). Identify an entry by `Id` and, when it has one, by its `Invoice` (`guid`, `friendlyVoucherCode`). An older SDK reads the new answer unchanged and `TransactionId` stays `Guid.Empty` there too.

**CheckUnique sees only your own operations, for every account (2026-12-23).** Through an API token every account, PayGram support and moderation included, sees only the invoices it is a party of and its own operations, with all their codes. A reference of someone else is answered exactly as one that does not exist: `Invoices` empty, `UniqueRequest.Status` `NotFound`. A unique key is looked up as the `unique` you sent, for support accounts too (no longer `{telegram id}:{unique}`). The withheld codes described below are therefore no longer answered; `Info.CodesWithheld` stays in the SDK, always false. Nothing changes for any other account, and no SDK update is needed.

**CheckUnique for support accounts (3.11, from 2026-10-31 to 2026-12-23).** An account sees only the invoices it is a party of and its own operations, with their codes: unchanged. An account with the bot's CanSeeTransactionInfo permission (PayGram support and moderation) sees every invoice of the client, but not the codes that redeem someone else's open voucher or red envelope (either code redeems it): there `invoiceCode` is the all-zero guid `00000000-0000-0000-0000-000000000000` and `friendlyVoucherCode` is null. **An all-zero `invoiceCode` means the code is withheld; trying to redeem it just answers not found.** The SDK flags it with `Info.CodesWithheld` (computed: a successful answer whose `InvoiceCode` is `Guid.Empty`; never in JSON); any SDK, older ones too, reads the answer as before. It still gets them for a payment request, an invoice it issued, a voucher already redeemed (a red envelope: closed), and a withdrawal, a deposit or a swap. `UniqueRequest.InvoiceCode` is null whenever the produced invoice is not listed with its codes (such a voucher, or an invoice not listed at all, e.g. a swap), and every invoice id in `UniqueRequest.Message` not listed with its codes reads `[withheld]` (the rest of the message unchanged). No field added, removed or retyped: `CodesWithheld` is the only addition, never written in JSON. Every other answer is written byte for byte as before. In JSON the all-zero `invoiceCode` is written by the API answers (it is a value like any other there); the stored format of `ToJson()`, which leaves default values out, leaves it out (read back, it is `Guid.Empty` again).

`CurrenciesManager` is a hosted service that keeps the `CurrenciesLib` conversion cache fed with PayGram's rates:

```csharp
services.AddSingleton(new PayGramBotClient(apiToken));
services.AddHostedService<CurrenciesManager>();
```

To point the client at another server, for example a test environment, pass its base URL: `new PayGramBotClient(apiToken, "https://test.example/PayGramUsers/")`.
