# third-party notices

## provider identification artwork

Fleet displays provider names and marks solely to identify compatible services
and the source of a usage reading. Fleet is an independent project. No
affiliation, endorsement, sponsorship, or partnership with any provider is
claimed or implied.

The files under `assets/providers/` are not covered by Fleet's MIT license.
Copyright and trademark rights in those names and marks remain with their
respective owners:

- Anthropic and Claude are trademarks or marks of Anthropic, PBC.
- OpenAI and Codex are trademarks or marks of OpenAI, L.L.C.
- xAI and Grok are trademarks or marks of X.AI LLC.
- Google and Google Antigravity are trademarks or marks of Google LLC.

The files were retrieved from provider-owned sites on 2026-07-27:

| file | provider source | sha-256 |
| --- | --- | --- |
| `claude.png` | [Anthropic favicon](https://cdn.prod.website-files.com/67ce28cfec624e2b733f8a52/681d52619fec35886a7f1a70_favicon.png) | `47718065aeeb968b381b070c66c90d9c3ae95b09a0ee24e78b9e12ae5c4f11c7` |
| `codex.png` | [OpenAI Codex app icon](https://images.ctfassets.net/j22is2dtoxu1/intercom-img-d177d076c9a5453052925143/49d5d812b0a6fcc20a14faa8c629d9fb/icon-ios-1024_401x.png) | `e799e2fa0d4149a2ec28fc595c8bfb4990bcbb478649791b42acff7cde6e805e` |
| `grok.ico` | [xAI favicon](https://x.ai/favicon.ico) | `fb0ad1c3708c11cd6c569608f4fc14fd5d51a5b29eb9309cf83916d40d0b6852` |
| `antigravity.png` | [Google Antigravity product mark](https://antigravity.google/assets/image/antigravity-logo.png) | `8f0b95d2d21dbf930b4d100e2fdc4505673e900a731aa56ea633a4b59c312799` |

Inclusion here does not grant downstream permission to reuse a provider's
artwork under Fleet's MIT license. Provider brand terms may change, and a
provider may require Fleet to change or stop using its mark.

## interface fonts

The native flyout embeds a subset of:

- **OKISO Sans** — licensed under the SIL Open Font License 1.1 (`native/FleetPanel/Assets/OKISOSans-OFL.txt`).


## Native usage popup

`aether_popup.dll` ships with Fleet. It contains the Aether Popup renderer,
which Fleet vendors under the MIT license, and the [windows-rs](https://github.com/microsoft/windows-rs)
crates, licensed under either the MIT or Apache 2.0 license. The vendored
source records its upstream revision and includes the license texts in
`native/AetherPopup`.
