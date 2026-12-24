# Signing

A supervisor proves every call after enrolment with its identity key: an ECDSA P-256 key pair, the public half enrolled
([enrolment-and-presence.md](enrolment-and-presence.md)). Signatures are ECDSA with SHA-256, in the IEEE P1363 form: `r`
then `s`, 32 bytes each, 64 in all (not DER).

There are two kinds, over different bytes, so that neither stands in for the other: a **beat**, signed in its body, and a
**signed request**, signed in two headers. [`vectors/signing.json`](vectors/signing.json) has one of each, made with a
test key, to check an implementation against.

## A beat

`heartbeat` and `goodbye` carry their signature in the body ([`signed-beat`](schemas/signed-beat.schema.json)):

```
signature = base64( ECDSA-P256-SHA256( UTF-8( "{id}\n{timestamp}" ) ) )
```

- `{id}`: the supervisor's id exactly as in the route.
- `{timestamp}`: the body's `timestamp_utc`, in UTC, written as `yyyy-MM-ddTHH:mm:ss.fffffffZ`: seven fractional digits,
  then `Z` (`2026-12-02T10:00:00.0000000Z`). The platform parses `timestamp_utc` and writes it this way to verify, so
  `timestamp_utc` itself may be any RFC 3339 form of the same instant.
- `\n`: one line feed.
- `base64`: standard, with padding.

The timestamp must be within **five minutes** of the platform's clock. The host report beside it (`os`, `architecture`,
`version`) is not signed: it is what an authenticated supervisor says of itself, shown and never relied on.

## A signed request

Every other route a supervisor calls carries two headers:

| Header | |
|---|---|
| `X-Cogito-Timestamp` | When it was signed, in Unix seconds; within **five minutes** of the platform's clock. |
| `X-Cogito-Signature` | The signature, base64url without padding. |

over the canonical string:

```
{purpose}\n{id}\n{timestamp}\n{body hash}
```

- `{purpose}`: the route's purpose, below.
- `{id}`: the supervisor's id as 32 lower-case hexadecimal digits, without hyphens.
- `{timestamp}`: the header's value, decimal digits.
- `\n`: one line feed; there is none after the body hash.
- `{body hash}`: SHA-256 of the body's bytes exactly as sent, base64url without padding. A request with no body hashes
  the empty string: `47DEQpj8HBSa-_TImW-5JCeuQeRkm5NMpJWZG3hSuFU`.

A body is at most 256 KiB (`413` above it).

### Purposes

One per route, so that a captured request can't be replayed as another kind, and the body's hash means a signature can't
be reused with another body.

| Purpose | Route |
|---|---|
| `cogito2-store-key` | `POST /supervisors/{id}/storekey` |
| `cogito2-events` | `GET /supervisors/{id}/events` |
| `cogito2-work` | `GET /supervisors/{id}/work` |
| `cogito2-work-report` | `POST /supervisors/{id}/work/{harness}/report` |
| `cogito2-connection-key` | `POST /supervisors/{id}/work/{harness}/key` |
| `cogito2-catalogue` | `POST /supervisors/{id}/catalogue` |
| `cogito2-preflight` | `POST /supervisors/{id}/preflight` |
| `cogito2-machine-report` | `POST /supervisors/{id}/machines/report` (since `1.5`) |
| `cogito2-machine-work-report` | `POST /supervisors/{id}/machines/work/report` (since `1.6`) |
| `cogito2-steps` | `POST /supervisors/{id}/steps` (since `1.14`) |
| `cogito2-logs-take` | `POST /supervisors/{id}/logs/take` (since `1.15`) |
| `cogito2-logs` | `POST /supervisors/{id}/logs` (since `1.15`) |

The platform verifies a request with the purpose of the route it arrived at, so a signature made for one purpose fails
on every other route. A purpose is never reused for another route; a new route gets a purpose of its own. The gateway's
routes (`/harnesses/…`) have purposes of their own, not listed here, and a supervisor's id is never a harness's.

### Answers to any signed request

Before a route's own answers, the platform checks the request:

| Answer | Meaning |
|---|---|
| `403` | The supervisor is refused ([refusals.md](refusals.md)): answered before the signature is looked at. |
| `404` | No supervisor has that id. |
| `409` | It hasn't enrolled a key. |
| `400` | A header is missing, or the timestamp is more than five minutes from the platform's clock. |
| `401` | The signature doesn't verify. |
| `413` | The body is larger than 256 KiB. |

## Keeping keys

The identity key's private half never leaves the supervisor's machine, and is never logged. Nothing in a signature is
secret, and nothing in [`vectors/`](vectors/) is anyone's key: they were made for the vectors alone.
