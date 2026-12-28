# AgentAccess

**Developer tool** · Source under review

Inspect native Windows controls and review proposed accessibility actions through a local runtime.

[Current scope](docs/STATUS.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md) · [Notices](THIRD_PARTY_NOTICES.md)

## Try a small example

Start with [`AgentAccess.sln`](AgentAccess.sln).

Inspect the ApprovalDesk and sample target projects. Build the solution with the SDK feature band in global.json. Start with inspection only and confirm the target process before any interaction.

## Scope and data

Use a disposable target for an initial inspection. Native control actions require a separate approval and focus check.

Use fictional inputs in a separate workspace. Keep credentials, personal data, exports and backups outside the checkout.

## Check the source

GitHub Actions checks the public documentation and builds the Windows solution. See the [CI scope](docs/PUBLIC_CI_SPEC.md) for the limits of hosted testing.

Use the .NET SDK specified in [global.json](global.json) on Windows. Start in a clean checkout at the repository root.

```sh
dotnet build AgentAccess.sln -c Release
```

Keep the sample target separate from applications with real data.

These checks cover selected components. See [validation boundaries](docs/STATUS.md) before using the results to assess a release.

## License

[Source-available evaluation](LICENSE) applies to the original project material. Third-party components retain their own terms.
