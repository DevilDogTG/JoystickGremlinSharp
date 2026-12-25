## What's new

- **Check for updates** (#74) — the About page has a new **Check for Updates** button. It asks
  GitHub for the latest release and, if there is a newer one, offers **Download Update**, which
  opens the installer download in your browser. The check only runs when you click it, and nothing
  is installed by itself.
- **Keyboard behaviors explained** (#77) — the behavior picker of **Map to Keyboard** now says in
  plain words what Hold, Toggle, Press Only and Release Only do, and when to choose which.
- **Punctuation keys by their symbol** (#81) — add keys such as `[`, `]`, `;`, `/`, `-` or `,` by
  typing the character instead of a name like `OemOpenBrackets`. The old names still work. A symbol
  stands for the physical key at its place on a US keyboard, so `{` presses the same key as `[`:
  add `LShift` as well if you want the shifted character.

## Bug fixes

- A key name the app does not know is no longer accepted without a word and then never pressed.
  **Map to Keyboard** refuses it with an "Unrecognized key" message, and the arrow key fields show a
  ⚠ next to it.

## Breaking changes

None. Profiles and settings from v12.1.0 work unchanged.

## Other

- Internal housekeeping without effect on the app: #75, #76, #78, #80.
