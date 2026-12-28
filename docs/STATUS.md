# AgentAccess · Current scope

Inspect native Windows controls and review proposed accessibility actions through a local runtime.

Use a disposable target for an initial inspection. Native control actions require a separate approval and focus check.

## Validation boundaries

Start with the [source instructions](../README.md) and the [example or implementation](../AgentAccess.sln). Compare the observed result with the expected behavior before relying on it.

Use the Windows SDK and .NET SDK feature band specified in `global.json`. Keep the sample target separate from applications with real data.

Run `python scripts/check-public-source.py` with Python 3.10 or later for an offline link and inventory check. It does not install dependencies, start a service or validate application behavior.

## Reporting results

Record the commit, operating system, tool versions, exact command and observed output. Distinguish source checks from interactive use, installation and release qualification. Mark checks that require unavailable inputs as unverified.

## Local review

See [local validation](PUBLIC_CI_SPEC.md), [Windows compatibility](SUPPORTED_WINDOWS_POLICY.md), [privacy](PRIVACY.md), [release operations](RELEASE_OPERATIONS.md) and [verification](RELEASE_VERIFICATION.md).
