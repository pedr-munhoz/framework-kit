# Security policy

## Reporting

Report a vulnerability privately: on the repository's Security tab, choose "Report a vulnerability". If that
button is not there, open an issue that asks for a private channel and gives no details.

## Supported versions

Only the latest tag is supported. Fixes ship in a new tag; existing tags are not moved.

## Disclosure rule

This repository is public, and its gates protect other repositories.

- Classify each finding as public or sensitive before writing it down. A finding is sensitive when knowing it
  helps someone get past a gate or read a secret.
- Exploit detail for a sensitive finding goes only in a draft security advisory.
- Public issues, commits, branches and pull requests for it have neutral titles and no exploit detail.
- Publish the advisory once a tag with the fix exists and pinned projects have had the chance to move to it.
- While nothing depends on the kit, fix in the open and quickly. Revisit this before the first project with users.
