# Security Policy

Cooling-chan runs with administrator rights and talks to a vendor firmware interface, so security reports matter.

## Supported versions

| Version | Supported |
|---|---|
| 1.0.x | Yes |
| < 1.0 | No |

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Use GitHub's private reporting instead:
[Report a vulnerability](https://github.com/Teyocesu/CoolingChan/security/advisories/new).

Include what you found, how to reproduce it and the impact you expect. You can expect a first answer within a few days.

## Scope

In scope, for example:

- Ways for a non-elevated process to make the elevated app run code or write files it should not.
- Problems with the scheduled tasks, the named events (`show` / `exit`) or the settings files.
- Fan control paths that could leave the fans stopped or too slow under load.

Out of scope: issues that require an attacker who is already an administrator on the machine.
