# Aether Popup

Fleet carries a source snapshot of the shared Aether Popup library so that a
clean checkout can build its flyout. Build it for x86_64-pc-windows-msvc and
package aether_popup.dll beside FleetPanel.exe. The C# binding and native DLL
must use the same ABI version.

This is the Aether Popup source snapshot from local upstream repository
`aether-popup`, commit `1b0220a4c7763f3ad85c5362fa14cce935fe5948`. It is covered by the included
MIT license. The Windows Rust bindings are from Microsoft windows-rs.
