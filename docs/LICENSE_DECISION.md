# License decision memo

## Status

No license has been selected. The private repository remains all rights reserved.

v0.7 prepares the decision but must not add a license without explicit owner authorization.

## Decision criteria

The selected license must align with:

- intended public use and adoption;
- whether commercial use is encouraged;
- whether modifications and redistribution are encouraged;
- patent protection;
- compatibility with dependencies and the MCP ecosystem;
- contribution policy;
- whether a commercial/hosted edition may exist later;
- security and support expectations;
- the owner’s willingness to accept external contributions.

## Primary options

### Apache License 2.0

Strengths:

- permissive commercial and private use;
- explicit patent grant and termination;
- common for infrastructure and developer tooling;
- compatible with broad adoption.

Tradeoffs:

- forks can remain proprietary;
- requires notices and license handling;
- does not require improvements to be shared.

### MIT License

Strengths:

- very short and widely understood;
- permissive commercial and private use;
- low adoption friction.

Tradeoffs:

- no detailed express patent grant;
- forks can remain proprietary;
- minimal governance language.

### Mozilla Public License 2.0

Strengths:

- file-level copyleft;
- modifications to covered files generally remain available;
- permits combination with proprietary code.

Tradeoffs:

- more compliance complexity;
- may reduce adoption in some commercial tooling environments;
- contribution and distribution boundaries require more explanation.

### GNU Affero General Public License v3

Strengths:

- strong reciprocal terms including network use.

Tradeoffs:

- materially reduces compatibility with proprietary integrations;
- likely conflicts with broad local developer-tool adoption;
- higher compliance and support burden.

## Current recommendation for later owner decision

Apache-2.0 is the likely default for a broadly adopted security-sensitive developer runtime because of its explicit patent terms and permissive integration model.

This is a recommendation only. No license file, SPDX declaration, package metadata, or public claim may be added until the owner explicitly selects a license.

## Questions requiring owner decision

1. Should commercial and proprietary integrations be permitted?
2. Should modified AgentAccess source files remain open?
3. Is an explicit patent grant important?
4. Will external contributions be accepted?
5. Is dual licensing or a future commercial edition anticipated?
6. Should sample/test assets use the same license?
7. Are any bundled third-party assets subject to separate terms?

## Required follow-up after selection

- add exact license text;
- add SPDX identifiers where appropriate;
- update README, package metadata, source headers only if policy requires them;
- create third-party notices;
- review dependency license compatibility;
- update contribution terms;
- update public release checklist.
