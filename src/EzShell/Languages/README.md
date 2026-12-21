# Translations

One JSON file per language: the English text on the left, the translation on the right. A text that is missing here shows in English, so a partial translation is fine.

The German, Spanish and French files were written by an AI model and have not been checked by a native speaker yet. Corrections are very welcome.

## Correct a translation

Edit the text on the right and open a pull request. Say which language you speak natively.

- Use the words Windows itself uses in your language (for example for *Pin to Start* or *This PC*).
- Keep `{0}`, `{1}` and `\n`. You can move them to where they fit in the sentence.
- Keep buttons and menu entries short.

## Add a language

1. Copy `de.json` to `<code>.json`, with the two-letter code of your language, and translate it.
2. Add the code and the language's own name to `Available` in [`Core/L.cs`](../Core/L.cs).
3. Run `dotnet test tests/EzShell.Tests`. It reports texts that no longer exist and placeholders that don't match.

Languages written from right to left need more work first: the windows don't mirror yet.
