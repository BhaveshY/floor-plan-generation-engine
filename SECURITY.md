# Security policy

## Supported versions

The `3.x` line.

## Model

The studio is a local tool: it binds to `127.0.0.1`, rejects other host headers, sends a strict
Content-Security-Policy, keeps no server-side state and calls no external services. Do not expose it on a network
without putting authentication in front of it.

## Reporting a vulnerability

Open a private security advisory on GitHub or contact the repository owner directly, with the affected version,
the input or request that triggers it, and the expected impact.
