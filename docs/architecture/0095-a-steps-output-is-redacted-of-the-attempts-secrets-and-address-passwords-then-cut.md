# ADR-0095: A step's output is redacted of its attempt's secrets and of passwords in addresses, then cut

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #87        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A step carries what a program wrote (feature 0087), and the platform keeps it and shows it to people
(cogitosystems/cogito2#356). What this repository writes prints no secret (Setup takes keys on standard input or sealed;
`KeyNeverWrittenTests`), but Setup and a bootstrap pass on the output of programs they run (apt, podman, systemd,
cloud-init), which on an owner's own machine may print a repository or proxy address with a password in it. Redaction
is a safeguard, not the design: the design is still that nothing secret is written.

## Decision

- **Redaction is the step scope's** (ADR-0092), applied to `output` and `arguments` before anything is cut, so a
  secret straddling the cut can't leave half of itself.
- **The values redacted** are those the scope is given, each replaced by `[redacted]` wherever it appears whole:
  - the supervisor's own: its store key and its identity key's private half, in the forms they are held (base64,
    base64url, PEM body), added when the scope opens;
  - the attempt's: the harness's connection key, added by `WorkReporter.GetConnectionKeyAsync`; a store key the
    supervisor holds for the harness, added where `SetupActions` reads it (`HeldKey`); any value a provider adds.
  A value shorter than 8 characters is not added, so that redaction can't erase ordinary text.
- **Passwords in addresses**: in any `scheme://user:password@host`, the password is replaced by `[redacted]`, whatever
  the scheme.
- **Sealed values are left out of `arguments`**: the value after `--key-sealed` and `--store-key-sealed` is written
  `[sealed]`. They are ciphertext for one machine, but a recorded command line has no need of them.
- **Standard input is never recorded**, not even whether there was any.
- **Then the output is made safe and cut**: control characters other than newline and tab are removed; it is cut to
  its last 64 KiB of UTF-8 at a character boundary, `cut` set when anything was left out here or by the channel
  (ADR-0094).

## Consequences

- A secret this supervisor knows never leaves it in a step, even if a program prints it; one it doesn't know (a
  customer's own token in an apt source) is caught only when it is in an address's password.
- Redaction costs a scan of each step's output per value: a handful of values over at most a few hundred KiB.
- A test can show it: a fake launcher that prints the connection key and an address with a password yields a step
  with neither.

## Alternatives Considered

- **Pattern-based redaction of anything that looks like a token** (long base64 runs, `password=`): erases evidence
  such as digests and versions, and still misses what doesn't match.
- **Redacting on the platform**: the platform doesn't know the supervisor's keys, and the text would already have left
  the machine.
