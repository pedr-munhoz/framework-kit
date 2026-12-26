# framework-kit

Check logic for the Solo Development Framework: an AI review gate, a developer sign-off and review
calibration, run from GitHub Actions by a project that pins this repository.

| Folder | Holds |
|---|---|
| `tools/` | The harness (`fk`), in C#. See [tools/README.md](tools/README.md). |
| `policy/`, `prompts/` | The review policy and prompts a project copies. |
| `calibration/` | Cases that measure the reviewer. See [calibration/README.md](calibration/README.md). |
| `template/` | The workflow a project copies. |
| `bootstrap/` | Scripts that set up a sandbox project and run drills. See [bootstrap/README.md](bootstrap/README.md). |
| `bootstrap/agent/` | Runs the AI agent as its own Linux user with a short-lived token. See [bootstrap/agent/README.md](bootstrap/agent/README.md). |

Build and test with .NET 10: `dotnet test tools/FrameworkKit.slnx` and `bash bootstrap/tests/run-tests.sh`.

Licensed under the [Apache License 2.0](LICENSE).
