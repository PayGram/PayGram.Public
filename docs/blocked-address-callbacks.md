# Blocked address callbacks: integration guide

PayGram keeps a list of withdrawal addresses it never pays. If your account is enabled for it, PayGram tells your callback URL when an address is **blocked** or **unblocked**, so you can keep your own copy of the list, and lets you read the whole list at any time.

- It is **off by default**. PayGram support enables it for your account: ask when your endpoint is ready. An account that is not enabled receives nothing, and the list endpoint answers it `AuthError`.
- A block is valid on **every network**.
- PayGram says only that an address is blocked or unblocked. There is no category, no score and nothing about who decided.

In short:

1. Handle `callbackType` 8: verify the signature, compare the `eventId` with the last one you hold for that address, store, answer 200.
2. Once support has enabled your account, load the list with `GetBlockedAddresses`.
3. Load it again from time to time (once a day is fine) and after any outage of yours, to realign.

## The callback

The same HTTPS `POST` as every other callback, to the same URL, signed in the same way. `callbackType` is `8` and the details are in `blockedAddressInfo`:

```json
{
  "id": 9120455,
  "dateUtc": "2026-12-28T09:14:03.12Z",
  "timestamp": 1798449243,
  "callbackData": null,
  "userCliId": "123456789",
  "balanceInfo": null,
  "moneySentInfo": null,
  "withdrawInfo": null,
  "invoiceInfo": null,
  "reportInfo": null,
  "expiredInfo": null,
  "blockedAddressInfo": {
    "eventId": 912,
    "entryId": 456,
    "event": "blocked",
    "address": "0x52908400098527886e0f7030069857d2e4169ee7",
    "networkFamily": "EVM",
    "dateUtc": "2026-12-28T09:14:03.12Z",
    "note": "Reported as used in a phishing campaign"
  },
  "hash": "…deprecated, ignore…",
  "callbackType": 8
}
```

The same address unblocked later:

```json
{
  "id": 9131870,
  "dateUtc": "2027-01-11T16:40:51.7Z",
  "timestamp": 1799685651,
  "userCliId": "123456789",
  "blockedAddressInfo": {
    "eventId": 913,
    "entryId": 456,
    "event": "unblocked",
    "address": "0x52908400098527886e0f7030069857d2e4169ee7",
    "networkFamily": "EVM",
    "dateUtc": "2027-01-11T16:40:51.7Z",
    "note": "Reported as used in a phishing campaign"
  },
  "callbackType": 8
}
```

(The null fields and `hash` are left out here for brevity.)

| Field | Type | Meaning |
|---|---|---|
| `eventId` | long | The id of this event. The same on every retry, and higher on every later event **of the same address**. Use it to drop repeats and to order the events (below). |
| `entryId` | long | The id of the entry of the list. The same in the `blocked` and in the `unblocked` event of one entry. An address blocked again later is a new entry with a higher id. |
| `event` | string | `blocked` or `unblocked`. |
| `address` | string | The address as PayGram stores it. |
| `networkFamily` | string or null | `EVM`, `TRON`, `BTC` or `LTC`, only when the format of the address proves it; otherwise null (for example a Bitcoin address starting with `1` or `3`, a format other coins share). For information only: the block is on every network. |
| `dateUtc` | datetime | When it was blocked, or unblocked. |
| `note` | string or null | The note PayGram wrote when it blocked the address: free text written by a person. It may contain ids (your own player ids, PayGram ids, Telegram ids) without saying which kind: show it to people, do not parse it. An `unblocked` event repeats that note; it does not say why the address was unblocked. |

Treat the fields as additive: ignore the ones you do not know. The .NET type is `UserCallbackBlockedAddress` (`UserCallbackInfo.BlockedAddressInfo`).

### Comparing addresses

- An EVM address (`0x` and 40 hexadecimal characters; if the `0x` is missing, add it) and one starting with `bc1` or `ltc1`: compare it **ignoring the case** (keep it in lower case as your key).
- Any other address (Tron, Bitcoin `1…` / `3…`): compare it **exactly**, the case matters.

## Verify the signature

As for every callback, over the **raw body as received**, before parsing it:

```
X-PayGram-Timestamp: 1798449245
X-PayGram-Signature: HEX( HMAC-SHA256( key = your Sign Seed in lowercase, "{timestamp}.{raw body}" ) )
```

Refuse a request whose signature does not match, or whose timestamp is more than 10 minutes from your clock. In .NET:

```csharp
using var reader = new StreamReader(Request.Body);
string body = await reader.ReadToEndAsync();
if (CallbackSignature.Validate(signSeed.ToLowerInvariant(), Request.Headers[CallbackSignature.TIMESTAMP_HEADER],
		Request.Headers[CallbackSignature.SIGNATURE_HEADER], body) == false)
	return Unauthorized();
```

The full procedure is in the [README, section 6](../README.md#6-verifying-the-callback-signature).

## What to answer, and the retries

- Answer **200** (any 2xx) as soon as the event is stored. Answer 200 also to a repeat and to an event you ignored because it is old.
- Any other answer, a timeout (a couple of seconds) or a connection error: PayGram sends the same event again **every 5 minutes for up to 15 days**, with a fresh timestamp and signature. The body, `id` and `eventId` stay the same.
- **404 or 410** mean that the endpoint is gone: PayGram slows down and gives up after about a day.
- These events have **their own queue**. One you do not accept holds back only the later blocked address events, never your payment callbacks, and a failing payment callback does not hold these.
- When callbacks are **pushed**, the payment ones are sent first. When PayGram blocks many addresses at once the events arrive one by one, and may take some minutes.
- Without a callback URL the events wait for `GetUpdates`. There they come **mixed with your payment callbacks**, oldest first, 20 at a time, with no priority: after many blocks a payment may be some pages away, so keep calling `GetUpdates` until it returns none.

## Order of the events

Events can arrive twice, and a retry can arrive late: an old `blocked` may come after the `unblocked` that followed it. Never apply them in order of arrival, and do not order them by date. For each address keep the **highest `eventId`** you applied, **also after an unblock**:

```
on event e:
    key  = normalized(e.address)
    last = stored eventId of key, or 0
    if e.eventId <= last:  answer 200 and stop          # a repeat, or late
    in one transaction:
        blocked(key) = (e.event == "blocked")
        eventId(key) = e.eventId                        # keep the row, do not delete it
        note(key)    = e.note
    answer 200
```

Compare an `eventId` only with those of the **same address**: between different addresses it says nothing about which came first. Gaps are normal.

## The list: `GetBlockedAddresses`

`POST https://pubapi.paygr.am/PayGramUsers/GetBlockedAddresses`, with your own API token: `Authorization: Bearer <token>`.

```json
{ "afterId": 0, "limit": 100 }
```

| Field | Meaning |
|---|---|
| `afterId` | `0` for the first page, then the `nextAfterId` of the page before. |
| `limit` | Addresses per page, 1 to 500; 0 or missing: 100. |

```json
{
  "addresses": [
    {
      "entryId": 456,
      "eventId": 912,
      "address": "0x52908400098527886e0f7030069857d2e4169ee7",
      "networkFamily": "EVM",
      "dateUtc": "2026-12-28T09:14:03.12Z",
      "note": "Reported as used in a phishing campaign"
    }
  ],
  "hasMore": false,
  "nextAfterId": 456,
  "message": "ResponseOK",
  "type": 62,
  "responseCode": 200,
  "success": true
}
```

- It returns the addresses blocked **now**, by `entryId`. The unblocked ones are not in it.
- `eventId` is the one of the `blocked` event of that entry: apply each item exactly as if that callback had arrived.
- `dateUtc` may be null on an old entry.
- `responseCode` 552 (`AuthError`): the token is not valid, or your account is not enabled.

In .NET: `PayGramBotClient.GetBlockedAddressesAsync(new GetBlockedAddressesRequest { AfterId = 0 })`.

### First load

Have the callback handler running first, then read the list: an address blocked while you read comes by callback, and the `eventId` rule settles every overlap.

### Realign

If your account was switched off (or suspended) and then on again, realign at once: the events of that time were not sent, and some from before it may be missing too. Late ones may still come: the `eventId` rule settles them.

Callbacks can be lost also in other ways: your endpoint was down for more than 15 days, it answered 404 for a day, you cancelled the pending ones with `CancelPendingCallbacks`, or, rarely, PayGram corrected the list by hand, which sends no callback. So realign regularly:

```
start = now
read every page into L                                  # stop if a page fails: never realign on a partial list
for each item of L:
    apply it as a "blocked" event                       # the eventId rule above
for each address you hold as blocked and not in L:
    if you applied its blocked event before start:
        mark it unblocked, keep its eventId
```

The last condition matters: an address blocked while you were reading may be missing from the pages.

## Checklist

- [ ] The signature is checked on the raw body, with a constant time comparison
- [ ] 200 is answered for repeats and old events too
- [ ] The highest `eventId` is kept per address, also after an unblock
- [ ] `0x…`, `bc1…`, `ltc1…` compared in lower case, the others exactly
- [ ] The whole list is read at the first load, and at least once a day, and after your account was switched off and on again
- [ ] If you poll: `GetUpdates` is called until it returns none
- [ ] A failed page never empties your list
- [ ] The note is treated as untrusted text: escape it before you show it, do not parse it

