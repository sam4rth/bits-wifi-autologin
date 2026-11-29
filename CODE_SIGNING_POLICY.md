# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## What gets signed

Only `BITS-Autologin.exe` built by the [Release workflow](.github/workflows/release.yml) on GitHub-hosted runners, directly from the source code in this repository. Nothing built on a personal machine is signed.

## Team roles

- Committers and reviewers: [sam4rth](https://github.com/sam4rth)
- Approvers (approve each signing request): [sam4rth](https://github.com/sam4rth)

All team members use multi-factor authentication on GitHub and SignPath.

## Privacy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

What it does send, and only for the purpose the user installed it for:
- The Wi-Fi username and password the user entered, only to the campus captive-portal login page on a private campus address.
- Connectivity checks to `http://www.gstatic.com/generate_204` and `http://cp.cloudflare.com/generate_204` (no data, just "am I online?").
- A once-a-day update check to the GitHub Releases API of this repository.

Passwords are stored only on the user's PC, encrypted with Windows DPAPI.
