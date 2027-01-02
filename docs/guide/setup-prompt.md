---
title: "Set up with your own AI"
description: "Generate a setup prompt with chargehand setup-prompt, paste it into your coding AI, and let it install chargehand, write a profile, check the setup and ask a first question."
order: 27
section: "Guides"
---

`chargehand setup-prompt` prints a markdown prompt for your own coding AI. The prompt gives that AI the steps to install or update chargehand, write a profile for a repository, check the setup with `doctor`, and try one read-only request.
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

The command needs no profile, agent CLI or network call to print the prompt.
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

## Generate the prompt

Run this from the repository you want to set up:
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

```bash
chargehand setup-prompt > "$HOME/chargehand-setup.md"
```

Open the file and paste it into an AI assistant that can run commands in that repository. If the assistant reads files, point it at the file instead.
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

## Choose the repository and profile

`setup-prompt` uses the current directory and the profile path from `CHARGEHAND_PROFILE`. Without that variable it uses `$HOME/.config/chargehand/profile.json`.
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

Name another repository or profile with the optional arguments:
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

```bash
chargehand setup-prompt /path/to/repository --profile "$HOME/.config/chargehand/my-profile.json"
```

The prompt prints both absolute paths, so the AI does not have to guess either.
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

## What the prompt asks the AI to do

1. Check for the .NET SDK, git and one agent CLI (`claude` or `opencode`). Stop when the SDK or git is missing, and wait for the person after an install or sign-in. <!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
2. Install or update chargehand and confirm `chargehand --version`. <!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
3. Create a starter profile at the printed path with `chargehand init`, keeping secret item names in the profile and values out. <!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
4. Run `chargehand doctor` and follow each `fix:` line. A check that needs a sign-in or credential waits for the person. <!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
5. Pin the current commit and send one read-only request with `chargehand run`, then read `claims` and any `error.action`. <!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
6. Optionally add chargehand as an MCP server to Claude Code, with links to the snippets for other clients. <!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
7. Report what passed, what still needs the person, and any error code with the command that produced it. <!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->

## What stays private

The prompt tells the AI not to print API keys, tokens or credential file contents. The profile holds secret item names, not values. When a step still fails, `chargehand report` writes a redacted support bundle to share.
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
<!-- cites: src/Chargehand/Onboarding/SupportBundle.cs -->

## Usage errors

`setup-prompt` takes one optional repository path and `--profile <path>`. Any other argument, or a path that is not a directory, prints its usage and exits 2.
<!-- cites: src/Chargehand/Onboarding/SetupPromptCli.cs -->
