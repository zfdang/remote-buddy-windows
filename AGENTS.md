# Windows project instructions

## Diagnostics and redaction

- Treat reconstructing the reported behavior as a requirement for both local runtime logs and the copied diagnostic report. Keep event order and timing, connection and session correlation, software and device versions, mapping decisions, and error context.
- Preserve verified remote-button and control diagnostics in full, including HID and ATT reports, key codes, report hex, lengths, handles, and firmware-specific details. Preserve stack traces and the path components needed to locate source and artifacts.
- Keep microphone audio and waveforms, speech transcripts, typing payloads, user-entered text, and clipboard contents out of diagnostics at the point of collection. Preserve device names and identifiers in runtime logs and copied diagnostics.
- In foreground app mapping diagnostics, preserve the executable basename, package family and match decision. Keep the full foreground installation path in the matching operation.
- Scope archive redaction to artifacts prepared for publication, such as `docs/audits`. Match identity fields by context and replace only their sensitive values. Preserve path suffixes, stack traces, and protocol bytes. Keep archive redaction separate from both `app.log` and the application's Copy Diagnostics output.
- Preserve supported hardware behavior. Verify that diagnostic and privacy changes retain the information needed to reproduce an issue and preserve button capture, including BthPort recovery for compatible G9N9N 0x011B remotes.
