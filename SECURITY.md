# Security Policy

## Supported versions

Security fixes go to the latest minor release line. Older lines and prereleases do not get fixes; upgrade to the latest release instead.

| Version | Supported |
|---|---|
| 1.0.x | Yes |
| 0.1.x | No |
| < 0.1.0, prereleases | No |

## Reporting a vulnerability

Please do not open a public issue, discussion or pull request for a security problem.

Report it privately through GitHub: [open a draft security advisory](https://github.com/Jeffeek/FstSharp/security/advisories/new) (Security tab, then **Report a vulnerability**).

Please include:

- the FstSharp version, .NET version and operating system;
- what an attacker controls (an FST file, a key, a regex pattern, a Levenshtein query);
- a minimal reproduction, ideally the smallest input file or pattern that triggers the problem;
- the impact you observed (crash, out-of-range read, hang, memory growth).

You can expect an acknowledgement within 7 days. Once the problem is confirmed, a fix is released as a patch version and a GitHub security advisory is published, crediting you unless you prefer otherwise. Please keep the details private until the advisory is out.

## Scope

FstSharp is meant to read files it did not write. These count as vulnerabilities:

- Any input file that makes a reader read out of range, or throw anything other than `InvalidDataException` (or `ObjectDisposedException` after `Dispose`). The [corruption contract](docs/ARCHITECTURE.md#corruption-contract) promises both.
- An input file that makes a lookup or cursor loop forever, or allocate without bound.
- A regex pattern or Levenshtein query that takes unbounded time or memory to construct despite the `maxStates` limit.
- Anything in the build or release pipeline that could put tampered code into the published NuGet package.

These are documented limitations, not vulnerabilities:

- Changing a file while it is open, or calling `Dispose` while another thread is still reading. Both are documented as unsupported.
- Opening a file does not check its checksum. Call `Verify()` for that. CRC32C detects accidental damage only; it does not protect against deliberate tampering, so use your own signature or hash if you need that.
- A file with very many keys being slow to stream, or a large `maxStates` using a lot of memory. Cost proportional to the input or the limit you chose is expected.
