# The store key

A supervisor keeps its identity key, and anything else secret, in an encrypted store on its machine. The store's key
comes from a **key source** it is told at start (cogito2 ADR-0263): sealed to the machine (`systemd`), from Azure Key
Vault (`keyvault`), or held by the platform and released to the supervisor at every start (`cogito2`, cogito2 ADR-0276).
Only `cogito2` is part of the protocol.

With key source `cogito2` the store can't hold the identity that asks for its key, so the identity key and the connection
live beside the store, not in it.

## `POST /supervisors/{id}/storekey`

Signed for `cogito2-store-key` ([signing.md](signing.md)). Body: [`release-request`](schemas/release-request.schema.json):
`ephemeral_key`, a P-256 public key made for this request alone, as an uncompressed point (65 bytes), base64url.

Answers `200` with [`release-response`](schemas/release-response.schema.json): `sealed_key`, the store key sealed to the
ephemeral key, and `tenant`. It opens with the ephemeral private key and the `info`
`cogito2-store-key|{tenant}|{id}` ([sealing.md](sealing.md)); the private key is then discarded, and nothing between the
platform and the supervisor's process sees the store key. The supervisor holds it in memory only, and zeroes it when it
is done.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `200` | The sealed key. | Open it. One that doesn't open, or a body without both properties, is not the platform's: refuse it. |
| `409` `urn:cogito2:supervisor:key-not-held` | The platform holds no key for it: its environment keeps its keys elsewhere. | Print the `detail` and stop: it was started with the wrong key source. |
| `409` with no problem type | It hasn't enrolled the identity it signed with. | Enrol ([enrolment-and-presence.md](enrolment-and-presence.md)), then ask again. |
| `403` | Refused ([refusals.md](refusals.md)). | Exit `3` or `5`, or wait. |
| `404` | No supervisor has that id. | Stop. |
| `400`, `401` | The point, the signature or the clock was refused. | Stop; one that waits (`--on-refusal wait`) logs it and asks again after its refusal retry, since its identity may be one the platform never enrolled, as after its data folder was lost. |
| `5xx`, no answer | | Try again, backing off. |

A supervisor asks at every start, before its store opens. With no key it can't start, and exits `2`
([refusals.md](refusals.md#exit-codes)).
