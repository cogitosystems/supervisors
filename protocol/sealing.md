# Sealing

A key the platform releases to a supervisor (its store key, [store-key.md](store-key.md); a harness's connection key,
[work.md](work.md)) is sealed to a public key the supervisor made for that request alone, so that nothing between the
platform and the supervisor's process can read it.

## The suite

HPKE ([RFC 9180](https://www.rfc-editor.org/rfc/rfc9180)), **base mode**, single shot:

| | | id |
|---|---|---|
| KEM | DHKEM(P-256, HKDF-SHA256) | `0x0010` |
| KDF | HKDF-SHA256 | `0x0001` |
| AEAD | AES-256-GCM | `0x0002` |

- **The recipient's key** is a P-256 key pair the supervisor makes for one request, and discards once the answer is
  opened. Its public half goes in the request as an uncompressed point (`0x04 ‖ x ‖ y`, 65 bytes), base64url without
  padding. The platform refuses a point that isn't on the curve.
- **A sealed value** is `enc ‖ ciphertext ‖ tag`: the sender's ephemeral public key as an uncompressed point (65 bytes),
  then the AEAD's output, whose last 16 bytes are the tag. It is sent base64url without padding.
- **`aad`** is empty.
- **`info`** binds what the value is for (below). A value opens only under the `info` it was sealed with.

A value that doesn't open (a changed byte, another key, another `info`) is refused. A supervisor treats an answer that
doesn't open as not the platform's, and never falls back to anything else.

## What each `info` binds

`info` is UTF-8, its parts joined by `|`. Ids are 32 lower-case hexadecimal digits.

| Value | `info` | Plaintext |
|---|---|---|
| A supervisor's store key | `cogito2-store-key\|{tenant}\|{supervisor id}` | The store key's bytes. |
| A harness's connection key | `cogito2-connection-key\|{tenant}\|{harness id}` | The connection key, UTF-8. |

`{tenant}` is the `tenant` the answer names ([`release-response`](schemas/release-response.schema.json)). Each `info`
starts with what the value is, and names whose it is, so that a value sealed for one purpose, tenant, supervisor or
harness opens for no other: a store key can't be passed off as a connection key, nor one supervisor's as another's. A
new kind of sealed value gets an `info` of its own.

## The vector

[`vectors/sealing.json`](vectors/sealing.json) holds a recipient key pair made for it alone (`private_key`, the scalar
`d`, 32 bytes; `public_key`, the uncompressed point), an `info`, an empty `aad`, a `plaintext`, and a `sealed` value that
opens to it, all base64url. An implementation opens `sealed` with the private key and reads `plaintext`; and what it
seals to `public_key` opens with `private_key`. HPKE seals with a new ephemeral key each time, so a value sealed again
differs from `sealed`, and still opens.
