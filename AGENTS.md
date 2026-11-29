# Instructions for AI assistants (Claude Code, Codex)

Both Claude Code and Codex read this file. Follow it on every task.

## About this project

IP Finder is a small Windows tool that helps security-system technicians find the IP
address of a camera or access panel plugged into their laptop. See `README.md` for what
it does and `REVIEW.md` for the architecture and the risky areas.

## The owner is learning to code

Mat owns this project and is using it to learn C# and Git. So:

- **Explain every change in plain English**: what you changed, why, and how it works.
  Assume he's comfortable with networking but new to programming.
- **Keep each change small**: one feature or fix at a time. If a task needs a big change,
  describe the plan first and wait for a yes.
- **Commit and push your own work.** Make one commit per change, with a clear one-line
  message, and push when the change builds. Pull first so you don't overwrite work from
  Mat or the other assistant. Tell Mat what you committed so he can follow along.
- If he asks a "why" or "how does this work" question, teach rather than just fixing.

## Rules for the code

- **Simple is better.** Prefer the plainest code that works. No clever abstractions.
- **No new dependencies.** C# on .NET Framework 4.8 with WinForms only. No NuGet packages.
  The app must stay one .exe that runs with nothing installed.
- Keep colours and fonts in the `Theme` section at the top of `UI.cs`.
- Never change the laptop's network settings without saving the originals first, and
  always restore them on exit (`NetConfig` in `Core.cs`).
- The default-logins feature only shows and copies credentials. Never make it type them
  into a device.
- Never put real passwords, client names or site details in the code or docs.

## Building

- `dotnet build -c Release` (needs the .NET SDK), or open `IPFinder.csproj` in Visual Studio.
- `IPFinder.exe --demo` runs the UI with fake devices and needs no admin rights.

## Reviewing another assistant's work

When asked to review, read the latest commit's diff and report, in this order: bugs,
anything that breaks the rules above, and anything that could be simpler. Don't rewrite
the code unless asked.
