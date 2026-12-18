# DNF100 direct TLS transport

`DNF100DirectTransport.dll` runs inside the launcher-owned, pinned x64 DNF process. DNF's actual TCP socket connects to the configured cloud IPv4 address. A per-socket worker performs Schannel TLS 1.2 and authenticated admission before publishing a native connection event. It has no localhost listener, desktop socket relay, companion process, service, or dependency on the desktop launcher's lifetime.

Build from the repository root with an already installed Zig 0.16.0:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ClientTools/DirectTransport/Build.ps1 -OutputDirectory '<launcher output directory>' -ZigPath '<installed zig.exe>'
```

Add `-RunTests` for the isolated native harness and .NET 10 `SslStream` fixture. `DIRECT_TRANSPORT_ZIG`, `QUICKTEST100_COMPILER`, and PATH are fallback compiler sources. The build does not install dependencies or launch DNF. Build.ps1 has a UTF-8 BOM for Windows PowerShell 5.1. Test-only loopback endpoints, ephemeral ports, forced 37-byte raw I/O and worker barriers are compiled only into the separate harness, never into the production DLL.

## Launcher ABI

Export: `DWORD WINAPI DirectTransportInitialize(void *configuration)`. Zero means installed; nonzero is a Win32 error. The launcher must authenticate the helper's manifest, validate the pinned client, and initialize the transport before allowing native core connections. Initialization verifies the native callsite bytes and original import pointers, installs connect last, restores memory protection, and rolls back partial changes. An unprovable rollback terminates the current process. The helper stays loaded for the entire DNF process lifetime. The launcher clears and frees its remote configuration only after the initializer thread has completed.

Cloud startup uses `DWORD WINAPI DirectTransportInitializeCallsites(void *configuration)` with a packed 344-byte wrapper: the existing 328-byte configuration, followed by U64 gate-page address at 328 and U64 dispatch-page address at 336. The launcher suspends its owned process, verifies all 17 native six-byte `FF15` callsites listed below and rejects active core frames or existing cloud sockets. It allocates one 8192-byte private block: an RX code page containing five immutable 76-byte wait gates and a shared initialization routine and an adjacent RW page containing five dispatch pointers. It redirects only these verified calls to their dedicated slots; all original IAT entries and client import proxies remain unchanged. The six-byte calls retain their original return addresses. Each gate first saves RCX/RDX/R8/R9 and reserves aligned shadow space, calls the shared initializer, then restores arguments and stack before the original 34-byte wait/tail-jump sequence. The initializer preserves RBX and uses an atomic Ready-to-Initializing transition so exactly one existing native caller loads the authenticated DLL and invokes its export; concurrent callers wait for completion. No late remote thread is required.

The launcher installs TCLS fields and required network compatibility patches before publishing Ready. The DLL verifies exact allocation ownership, page protections, gate bytes, self/slot addresses and all 17 rewritten callsites. It publishes send/recv/close/WSAAsyncSelect then connect using compare-exchange. Failure after any publication terminates the owned process; zero-publication failure safely clears initialization state. Launcher callsite-write failures restore and verify all touched instructions before resuming; failed restoration terminates the owned process. The launcher reads explicit states and the full 64-bit module address; thread termination is not treated as DLL-load success. Initialization failures record their error, keep network gates closed and fail the owned startup. The launcher clears remote ticket bytes only after the shared initializer reports completion. Both pages live until process exit. Legacy direct and gated IAT initializers retain their strict original validation and are not the current cloud startup path.

Packed little-endian configuration, version 1, exactly 328 bytes:

| Offset | Type | Meaning |
| --- | --- | --- |
| 0 | U32 | Size, 328 |
| 4 | U32 | Version, 1 |
| 8 | char[16] | Canonical, terminated IPv4; first octet 1..223; production excludes 127/8 |
| 24 | byte[32] | Exact DER certificate SHA256 from authenticated launch metadata |
| 56 | I64 | Ticket expiry, Unix seconds; future and at most 43,500 seconds (12 hours plus 5 minutes) |
| 64 | U32 | Exact ticket bytes including newline |
| 68 | char[256] | ASCII ticket, remaining bytes zero |
| 324 | U32 | Expected NativeTownProfile140, 0 or 1 |

Ticket: `S9A1-DIRECT/1 cloud:MID|UnixExpiry|Nonce32Hex|Hmac64Hex\n`. The native helper checks boundaries and canonical fields; the service validates the HMAC. The ticket travels only inside TLS. Reply: `S9A1-DIRECT-OK0\n` or profile 1; the configured profile must match. No native game packet is modified for admission. The 5-minute allowance applies only to the maximum remaining lifetime to tolerate clock differences; it does not change the signed expiry or permit an expired ticket. An existing connection can outlive the launch-ticket expiry; a new connection cannot use an expired ticket.

The endpoint is both the TCP IPv4 address and TLS server name. Certificate checks cover constant-time SHA256 pin comparison, validity, server EKU, SSL hostname/IP SAN policy and chain constraints. The authenticated pin supplies trust for the deployment's self-signed certificate. Unknown-root and online-revocation lookup failures are ignored; endpoint name, certificate time and other chain errors remain failures. Certificate validation performs no network retrieval. There is no plaintext fallback and no TLS protocol below 1.2.

Compiled ports: 7001, 10019, 10501, 10252, 10063, 10023, 10032, 10045, 10050, 10054, 10066, 10067, 10068, 10069, 10071, 10072, 10073, 10074, 10075, 10076, 10078. A verified core connect call targeting another endpoint fails closed. Other callers and sockets retain their existing Winsock implementation.

## Native evidence and supported surface

Runtime diagnosis also established that a late remote thread can exit with `0xFFFFFFFF` before its first instruction executes, leaving the DLL absent. Therefore a nonzero thread exit code cannot prove LoadLibrary success. The initialization route uses existing native callers and explicit completion state.

Read-only runtime evidence explains why system-export equality is unsuitable here: this client resolves its five Winsock IAT slots to private caller-sensitive proxies. Their bodies save arguments, pass the original return address to DNFBase.dll's resolver at RVA `1B1080`, restore arguments and tail-transfer to the resolved target. The resolver jumps to RVA `1C59A87`; captured resolver bytes match DNFBase.dll SHA256 `5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA`. Calling a proxy as a normal helper function would change its return-address input. The dedicated-callsite route neither trusts arbitrary private pointers nor invokes those proxies from a different caller. All 17 live original call instructions matched the frozen snapshot. Startup waits within its existing deadline until those original signatures are available, leaving TCLS and IAT unchanged while pending.

Disk client SHA256: `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`, 97,925,648 bytes. Existing unpacked executable-section snapshot SHA256: `DBF5826883B138768F3698A6823976DFAAEACEB620291527D7E391D602AA2EA1`, image base `0x140000000`, RVA `[1000,7155000)`. RVAs below are image-relative. Research reused that matching read-only snapshot and the original import metadata; the configured REA runtime was unavailable. No new Ghidra result or game execution is claimed.

| Hook | DNF IAT RVA | Proven core calls |
| --- | --- | --- |
| connect | 07156178 | Channel 0331FB3F; game 051AB23D |
| send | 07156138 | Channel 0332037C/0332047D/0332053D/0332063C; game 051AF20E |
| recv | 07156140 | Channel 03320151 (MSG_PEEK), 03320176; game 051AED15 |
| closesocket | 07156148 | Channel 0331FBA1/0331FE10/0331FE5F; game 051AB5BA |
| WSAAsyncSelect | 07156090 | Game 051AB180/051AB3BD/051AEB0D |

The game registers HWND message 0x464 with FD_CONNECT, then FD_READ/FD_WRITE/FD_CLOSE. `04FB0BDF → 051AEC00` proves the receive path connects to the existing game codec; `04FB123B → 051AB330` proves the connection callback. The channel path is blocking and peeks one byte before consuming up to 256 bytes. The observed core paths do not use IOCP, WSASend, WSARecv, select, ioctlsocket, or ConnectEx. Ancillary paths use some of those APIs; this helper does not virtualize arbitrary Winsock programs or unrelated modules.

Each connection has bounded 256 KiB send/receive rings, a 256 KiB encrypted input budget, a 64 KiB plaintext record buffer and a 64 KiB encrypted output buffer; at most 32 socket entries exist. Sending returns accepted plaintext counts; the worker retains partial TLS output until sent. MSG_PEEK never consumes plaintext. Async FD_READ rearming follows native recv calls, including MSG_PEEK; FD_WRITE is posted initially and when a previously full send ring frees capacity. FD_CLOSE waits for buffered plaintext to drain. TLS truncation is an error, not a clean EOF. Closing cancels and joins the worker before closing/removing the real socket, protecting handle reuse.

## Verification

Configuration validation and immutable-gate validation were each first observed failing with their implementations absent, then passing. Gate tests independently construct the shared bytes and reject writable/RWX memory, altered bytes, shifted pointers and incorrect image, export or gate kind. The native harness also verifies all five stored Winsock function pointers equal the actual `GetProcAddress(WS2_32.dll, name)` addresses under the release Zig toolchain. The production DLL harness checks all three exported Win64 entry points, invalid configuration rejection and refusal to initialize inside an unrelated executable. Callsite tests execute the actual wait-gate machine code and verify register/stack arguments, original return address and return value across publication. They retain captured private pointer values in an inaccessible fake IAT page, verify every callsite and page-protection rejection, check each partial CAS failure, and observe process exit after partial publication in an isolated harness child. Independent `SslStream` tests cover blocking channel MSG_PEEK, async HWND events, full queue backpressure, ring wrap, 786,949-byte byte-exact traffic, forced partial raw I/O, differing TLS record boundaries, wrong pin/ticket/profile, expired certificate, wrong IP SAN, cancellation/join, clean TLS EOF and unrelated socket passthrough. Certificate private keys are ephemeral fixture data and never enter the source tree. Production builds strip debug information and suppress the import library; packaging without `-RunTests` emits only the DLL.

Relevant Microsoft contracts: [WSAAsyncSelect and event rearming](https://learn.microsoft.com/en-us/windows/win32/api/winsock2/nf-winsock2-wsaasyncselect), [Schannel context creation](https://learn.microsoft.com/en-us/windows/win32/secauthn/creating-an-schannel-security-context), [Schannel stream buffers](https://learn.microsoft.com/en-us/windows/win32/secauthn/stream-contexts). TLS renegotiation is rejected; the deployment uses TLS 1.2. Installation into the actual game and cloud end-to-end game behavior remain `NOT_OBSERVED`; isolated interoperability is not game UI acceptance.
