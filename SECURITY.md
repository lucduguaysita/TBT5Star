# Security Policy

## Supported versions

TBT5Star has no numbered releases yet. Security fixes go into the `main` branch only, so please check that the
problem still happens on the latest `main` before reporting it.

## Reporting a vulnerability

**Please do not open a public issue for a security problem.**

Report it privately through GitHub instead:
[**Report a vulnerability**](https://github.com/lucduguaysita/TBT5Star/security/advisories/new)
(the *Security* tab of this repository → *Report a vulnerability*).

Please include:

- what an attacker can do, and what they need first (a local account, another process running on the PC, a
  malicious USB device...);
- steps to reproduce, or a proof of concept;
- the Windows version and the TBT5Star commit you tested.

You should get a first reply within a week. Once the problem is confirmed, a fix is prepared in a private fork
and the advisory is published when the fix is on `main`. You are credited in the advisory unless you would
rather not be.

## Scope

TBT5Star runs as the signed-in user, without administrator rights. Its web server listens only on a random port
on `127.0.0.1`, and the pages are shown in an embedded WebView2 window. Things that are in scope, for example:

- another local process or a web page in a browser using the loopback server to run code, read data or change
  what the app does;
- script injection into the pages through device names, hardware IDs, event log text or other data the app
  displays (a USB device can report any name it likes);
- the app writing to, locking or otherwise affecting a disk, when it is only supposed to query it;
- anything that makes the app crash or hang from data a plugged-in device controls.

Out of scope:

- problems in Windows, WebView2 or the .NET runtime themselves: please report those to Microsoft;
- problems in the bundled third-party files (`Resources/*.ids`, `wwwroot/lib/`): please report those to their
  projects, though a note that the copy here needs updating is welcome as a normal issue;
- attacks that already need administrator rights on the PC.
