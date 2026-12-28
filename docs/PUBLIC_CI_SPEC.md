# Public source checks

The read-only workflow runs on pull requests and pushes to main. It checks documentation on Linux and runs the public readiness script and the Release build on Windows. It uses no deployment secrets and publishes no builds. Review the workflow and its digest together when changing these jobs.

Run `python scripts/check-public-source.py`, `pwsh -File scripts/public-readiness-check.ps1` and `dotnet build AgentAccess.sln -c Release` in a clean Windows checkout to reproduce the checks.

Native Windows validation requires a separate controlled session. Passing CI does not qualify a release, certify accessibility or authorize desktop automation.
