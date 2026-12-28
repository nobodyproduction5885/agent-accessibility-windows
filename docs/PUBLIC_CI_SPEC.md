# Local validation

No `.github/workflows` file may be added under the current local validation policy. Use `python scripts/check-public-source.py` and `pwsh -File scripts/public-readiness-check.ps1` in a clean source checkout. Native Windows validation requires a separate controlled session.
